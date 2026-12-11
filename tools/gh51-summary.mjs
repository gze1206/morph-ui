import {createHash} from 'node:crypto';
import {readFile} from 'node:fs/promises';
import {resolve} from 'node:path';
import {gh51PairedSummary, readGh51RawSamples} from './phase2-benchmark.mjs';

const pilotReason = 'pilot sample; not a registered formal measurement';
const directions = ['lower-is-better', 'higher-is-better'];
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');

// A block's process evidence decides whether its samples can be used at all: every process finished, the isolation
// helper, source, inputs and external files did not change, and the registration was authenticated.
export function gh51BlockProblems(evidence) {
  const problems = [];
  if (evidence.processesComplete !== true) problems.push('processesComplete is false');
  if (evidence.isolationAfter !== 'unchanged') problems.push(`isolation ${evidence.isolationAfter ?? 'not rechecked'}`);
  const after = evidence.fixed?.after;
  if (evidence.fixed?.applied !== true || !after) problems.push('fixed section not applied');
  else {
    if (after.source !== 'clean') problems.push(`source ${after.source}`);
    if (after.inputs !== 'unchanged') problems.push(`inputs ${after.inputs}`);
    if (after.external !== 'unchanged') problems.push(`external files ${after.external}`);
  }
  if (evidence.registration?.authenticated !== true) problems.push('registration not authenticated');
  return problems;
}

export async function readGh51BlockEvidence(file, {planId, runId}) {
  const entry = file.processes;
  if (typeof entry?.path !== 'string' || !/^[0-9a-f]{64}$/.test(entry.sha256 ?? '')) throw new Error('Missing process evidence for ' + file.path);
  const bytes = await readFile(entry.path);
  if (sha256(bytes) !== entry.sha256) throw new Error('Process evidence hash mismatch: ' + entry.path);
  let evidence;
  try { evidence = JSON.parse(bytes.toString('utf8')); } catch { throw new Error('Invalid process evidence JSON: ' + entry.path); }
  if (evidence?.freeze?.planId !== planId || evidence.start?.planId !== planId || evidence.runId !== runId || !Number.isSafeInteger(evidence.blockIndex)) {
    throw new Error('Process evidence does not name this plan and run: ' + entry.path);
  }
  return evidence;
}

// GH-51 AC-17, in part: sample counts, ceil(p x n) p50 and p95, and paired differences for one run. Recording the
// registered noise, gain and regression criteria is not done here.
// The plan's summary section fixes the planned attempts and the comparisons (baseline, candidate); each metric carries
// its own direction. Every block file comes with its process evidence; a block whose evidence is not intact is kept out
// of every summary with the reason. Pilot samples are excluded, so they never enter the formal summary; for a pilot plan
// a descriptive view reads the values excluded only for being pilot samples, for planning, and is not for judgment.
export async function summarizeGh51Run({planBytes, runId, files}) {
  if (!(planBytes instanceof Uint8Array)) throw new TypeError('Plan must be exact bytes');
  const planId = sha256(planBytes);
  const plan = JSON.parse(Buffer.from(planBytes).toString('utf8'));
  const summary = plan.summary;
  if (!summary || !Number.isSafeInteger(summary.attempts) || summary.attempts < 1 || !Array.isArray(summary.comparisons) || !summary.comparisons.length ||
      summary.comparisons.some(x => Object.hasOwn(x, 'direction')) || !Array.isArray(plan.metrics) || !plan.metrics.length) throw new Error('Invalid summary plan');
  if (plan.metrics.some(metric => !directions.includes(metric?.direction))) throw new Error('Every metric needs a direction');
  if (!Array.isArray(files) || !files.length) throw new Error('Invalid raw files');
  const seen = new Set();
  for (const file of files) {
    const keys = [file?.path, file?.processes?.path].filter(path => typeof path === 'string')
      .map(path => process.platform === 'win32' ? resolve(path).toLowerCase() : resolve(path));
    if (typeof file?.path !== 'string' || [...keys, file.sha256].some(key => seen.has(key))) throw new Error('Duplicate raw file');
    for (const key of [...keys, file.sha256]) seen.add(key);
  }

  const samples = [];
  const blocks = [];
  for (const file of files) {
    const raw = await readGh51RawSamples(file.path, {sha256: file.sha256, planId, runId});
    const evidence = await readGh51BlockEvidence(file, {planId, runId});
    if (raw.samples.some(sample => sample.block !== evidence.blockIndex)) throw new Error('Process evidence names another block: ' + file.processes.path);
    const reasons = gh51BlockProblems(evidence);
    blocks.push({block: evidence.blockIndex, path: file.path, usable: reasons.length === 0, reasons});
    samples.push(...raw.samples.map(sample => reasons.length
      ? {...sample, status: 'excluded', reason: `block evidence: ${reasons.join('; ')}`, value: Number.isFinite(sample.value) ? sample.value : null}
      : sample));
  }
  blocks.sort((a, b) => a.block - b.block);

  const header = {planId, runId};
  const scope = metric => ({engine: plan.target?.engine, workload: plan.target?.workload, stage: plan.target?.stage, cache: plan.cache,
    metric: metric.name, unit: metric.unit});
  // Only values excluded for being pilot samples are read as values; any other exclusion stays excluded.
  const asValues = rows => rows.map(sample => {
    if (sample.status !== 'excluded' || sample.reason !== pilotReason || !Number.isFinite(sample.value)) return sample;
    const {reason, ...rest} = sample;
    return {...rest, status: 'ok'};
  });

  const summaries = [];
  for (const metric of plan.metrics) {
    const rows = samples.filter(sample => sample.metric === metric.name);
    for (const comparison of summary.comparisons) {
      const config = {groups: plan.groups, baseline: comparison.baseline, candidate: comparison.candidate, direction: metric.direction,
        attempts: summary.attempts, scope: scope(metric)};
      const formal = gh51PairedSummary(header, config, rows);
      const pilotDescriptive = plan.kind === 'pilot'
        ? {forJudgment: false, reason: 'pilot samples are excluded; descriptive statistics for planning only', ...gh51PairedSummary(header, config, asValues(rows))}
        : null;
      summaries.push({metric: metric.name, unit: metric.unit, direction: metric.direction, baseline: comparison.baseline, candidate: comparison.candidate,
        formal, pilotDescriptive});
    }
  }
  return {planId, runId, kind: plan.kind, files: files.map(({path, sha256: hash, processes}) => ({path, sha256: hash, processes: {path: processes.path, sha256: processes.sha256}})),
    blocks, summaries};
}

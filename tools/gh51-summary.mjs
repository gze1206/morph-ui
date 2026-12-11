import {createHash} from 'node:crypto';
import {resolve} from 'node:path';
import {gh51PairedSummary, readGh51RawSamples} from './phase2-benchmark.mjs';

// GH-51 AC-17: one run's summary from its block files. The plan's summary section fixes the planned attempts and the
// comparisons (baseline, candidate, direction); every metric of the plan is summarized for every comparison.
// Pilot samples are excluded, so they never enter the formal summary. For a pilot plan a descriptive view reads the
// excluded values instead; it is for noise and warm-up planning and is marked as not for judgment.
export async function summarizeGh51Run({planBytes, runId, files}) {
  if (!(planBytes instanceof Uint8Array)) throw new TypeError('Plan must be exact bytes');
  const planId = createHash('sha256').update(planBytes).digest('hex');
  const plan = JSON.parse(Buffer.from(planBytes).toString('utf8'));
  const summary = plan.summary;
  if (!summary || !Number.isSafeInteger(summary.attempts) || summary.attempts < 1 || !Array.isArray(summary.comparisons) || !summary.comparisons.length ||
      !Array.isArray(plan.metrics) || !plan.metrics.length) throw new Error('Invalid summary plan');
  if (!Array.isArray(files) || !files.length) throw new Error('Invalid raw files');
  const seen = new Set();
  for (const file of files) {
    const path = typeof file?.path === 'string' ? resolve(file.path) : '';
    const key = process.platform === 'win32' ? path.toLowerCase() : path;
    if (!key || seen.has(key) || seen.has(file.sha256)) throw new Error('Duplicate raw file');
    seen.add(key);
    seen.add(file.sha256);
  }

  const samples = [];
  for (const file of files) {
    const raw = await readGh51RawSamples(file.path, {sha256: file.sha256, planId, runId});
    samples.push(...raw.samples);
  }
  const header = {planId, runId};
  const scope = metric => ({engine: plan.target?.engine, workload: plan.target?.workload, stage: plan.target?.stage, cache: plan.cache,
    metric: metric.name, unit: metric.unit});
  // Pilot samples carry their measured value with status excluded; the descriptive view reads them as values.
  const asValues = rows => rows.map(sample => {
    if (sample.status !== 'excluded' || !Number.isFinite(sample.value)) return sample;
    const {reason, ...rest} = sample;
    return {...rest, status: 'ok'};
  });

  const summaries = [];
  for (const metric of plan.metrics) {
    const rows = samples.filter(sample => sample.metric === metric.name);
    for (const comparison of summary.comparisons) {
      const config = {groups: plan.groups, baseline: comparison.baseline, candidate: comparison.candidate, direction: comparison.direction,
        attempts: summary.attempts, scope: scope(metric)};
      const formal = gh51PairedSummary(header, config, rows);
      const pilotDescriptive = plan.kind === 'pilot'
        ? {forJudgment: false, reason: 'pilot samples are excluded; descriptive statistics for planning only', ...gh51PairedSummary(header, config, asValues(rows))}
        : null;
      summaries.push({metric: metric.name, unit: metric.unit, baseline: comparison.baseline, candidate: comparison.candidate, formal, pilotDescriptive});
    }
  }
  return {planId, runId, kind: plan.kind, files: files.map(({path, sha256}) => ({path, sha256})), summaries};
}

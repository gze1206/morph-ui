import {createHash} from 'node:crypto';
import {lstat, readFile} from 'node:fs/promises';
import {join} from 'node:path';
import {gh51FormalValidityRule, verifyGh51FormalPlan} from './gh51-formal.mjs';
import {gh51BlockOrder, gh51BlockProgress, gh51CandidateDecision, gh51PairedSummary, readGh51RawSamples} from './phase2-benchmark.mjs';

const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
const exists = async path => { try { await lstat(path); return true; } catch (error) { if (error.code === 'ENOENT') return false; throw error; } };
const flip = direction => direction === 'lower-is-better' ? 'higher-is-better' : 'lower-is-better';
const validRef = ref => typeof ref === 'string' && ref.startsWith('docs/benchmarks/gh-51/') &&
  ref.split('/').every(part => part && part !== '.' && part !== '..' && /^[A-Za-z0-9._-]+$/.test(part));

function readPlan(planBytes) {
  if (!(planBytes instanceof Uint8Array)) throw new TypeError('Plan must be exact bytes');
  return {planId: sha256(planBytes), plan: verifyGh51FormalPlan(JSON.parse(Buffer.from(planBytes).toString('utf8')))};
}

// Checks that one attempt's evidence agrees with its samples: the same series, attempt, order and validity rule, one
// sample per group and metric, all `ok` when the attempt is valid and none `ok` when it is not.
function checkAttempt(plan, series, attempt, evidence, samples, name) {
  const order = gh51BlockOrder(plan.groups, attempt);
  if (evidence?.formal !== true || evidence.series !== series.cache || evidence.attempt !== attempt || evidence.warmup !== series.warmup ||
      evidence.validity !== gh51FormalValidityRule || typeof evidence.blockValid !== 'boolean' || !Array.isArray(evidence.order) ||
      evidence.order.length !== order.length || order.some((group, i) => evidence.order[i] !== group)) throw new Error(`Attempt evidence does not match ${name}`);
  const keys = new Set();
  for (const sample of samples) {
    const key = `${sample.group}\n${sample.metric}`;
    if (sample.block !== attempt || sample.cache !== series.cache || keys.has(key) ||
        (evidence.blockValid ? sample.status !== 'ok' : sample.status === 'ok')) throw new Error(`Attempt evidence does not agree with the samples of ${name}`);
    keys.add(key);
  }
  if (keys.size !== plan.groups.length * plan.metrics.length ||
      plan.groups.some(group => plan.metrics.some(metric => !keys.has(`${group}\n${metric.name}`)))) throw new Error(`Attempt evidence does not agree with the samples of ${name}`);
}

// GH-51 AC-17: summarizes one formal run directory as runGh51FormalRun leaves it. Every attempt file is read with its
// hash and its process evidence, which must agree with the samples. Each series is summarized separately (sample counts,
// ceil(p x n) p50 and p95, paired differences) next to the registered comparison: the primary metric in its own
// direction and each guardrail as a regression (direction flipped, so the difference is candidate minus baseline for a
// lower-is-better metric). Problems that keep the run out of a decision make `usable` false; they are listed, not thrown:
// registration not authenticated, fixed section not applied, public path check off, run.stopped.json or run.lock present,
// a series that did not finish, an attempt without its end time, a collector that does not report measurementReady true.
// The run's end is the latest endedAt of its attempts.
export async function summarizeGh51FormalRun({planBytes, runDir, runRef}) {
  const {planId, plan} = readPlan(planBytes);
  if (!validRef(runRef)) throw new Error('Invalid run reference');
  let run;
  try { run = JSON.parse(await readFile(join(runDir, 'run.json'), 'utf8')); } catch { throw new Error('Missing or invalid run.json'); }
  if (run?.start?.planId !== planId) throw new Error('The run belongs to another plan');
  const runId = run.runId;
  if (typeof runId !== 'string' || !/^formal-[A-Za-z0-9._-]+$/.test(runId)) throw new Error('Invalid formal run ID');
  const startTime = Date.parse(run.start.timestamp);
  if (typeof run.start.timestamp !== 'string' || !Number.isFinite(startTime)) throw new Error('Invalid run start');

  const problems = [];
  if (run.registration?.authenticated !== true) problems.push('registration not authenticated');
  if (plan.fixed && run.fixed?.applied !== true) problems.push('fixed section not applied');
  if (run.publicCheck?.applied !== true) problems.push('public path check not applied');
  const stopFile = join(runDir, 'run.stopped.json');
  if (await exists(stopFile)) {
    let stop;
    try { stop = JSON.parse(await readFile(stopFile, 'utf8')); } catch { stop = null; }
    problems.push(`run stopped: ${typeof stop?.reason === 'string' ? stop.reason : 'unreadable run.stopped.json'}`);
  }
  if (await exists(join(runDir, 'run.lock'))) problems.push('run.lock present: an invocation is running or ended without removing it');
  let end = null;
  const notReady = new Set();

  const files = [];
  const seriesRows = [];
  const comparisons = [];
  const header = {planId, runId};
  for (const series of plan.series) {
    const validity = [];
    const samples = [];
    for (let attempt = 0; ; attempt++) {
      const name = `${series.cache}-${attempt}`;
      const output = join(runDir, name + '.jsonl'), processes = output + '.processes.json';
      const [hasOutput, hasProcesses] = [await exists(output), await exists(processes)];
      if (!hasOutput && !hasProcesses) {
        if (await exists(join(runDir, name + '.started.json'))) problems.push(`attempt ${name} started without a record`);
        break;
      }
      if (!hasOutput || !hasProcesses) throw new Error(`Attempt ${name} is missing its samples or its evidence`);
      const [rawBytes, evidenceBytes] = [await readFile(output), await readFile(processes)];
      const raw = await readGh51RawSamples(output, {sha256: sha256(rawBytes), planId, runId});
      let evidence;
      try { evidence = JSON.parse(evidenceBytes.toString('utf8')); } catch { throw new Error(`Invalid attempt evidence for ${name}`); }
      checkAttempt(plan, series, attempt, evidence, raw.samples, name);
      if (typeof evidence.endedAt !== 'string' || !Number.isFinite(Date.parse(evidence.endedAt))) problems.push(`attempt ${name} has no end time`);
      else if (end === null || Date.parse(evidence.endedAt) > Date.parse(end)) end = evidence.endedAt;
      for (const collector of evidence.collectors ?? []) if (collector?.measurementReady !== true) notReady.add(collector?.group);
      validity.push(evidence.blockValid);
      samples.push(...raw.samples);
      files.push({ref: `${runRef}/${name}.jsonl`, sha256: sha256(rawBytes)}, {ref: `${runRef}/${name}.jsonl.processes.json`, sha256: sha256(evidenceBytes)});
    }
    let status = 'not-started';
    if (validity.length) {
      try { status = gh51BlockProgress(series, validity); } catch { throw new Error(`Attempt evidence of series ${series.cache} continues after its stop`); }
    }
    if (status === 'continue' || status === 'not-started') problems.push(`series ${series.cache} did not finish (${status})`);
    seriesRows.push({cache: series.cache, status, attempts: validity.length, valid: validity.filter(Boolean).length});
    if (!validity.length) continue;
    const summary = (metric, direction, comparison) => gh51PairedSummary(header, {groups: plan.groups, baseline: comparison.baseline,
      candidate: comparison.candidate, direction, attempts: validity.length,
      scope: {...plan.target, cache: series.cache, metric: metric.metric, unit: metric.unit}}, samples.filter(sample => sample.metric === metric.metric));
    for (const comparison of plan.comparisons) {
      comparisons.push({series: series.cache, baseline: comparison.baseline, candidate: comparison.candidate, criteria: comparison,
        primary: summary(comparison.primary, comparison.primary.direction, comparison),
        guards: Object.fromEntries(comparison.guardrails.map(guard => [guard.metric, summary(guard, flip(guard.direction), comparison)]))});
    }
  }
  if (notReady.size) problems.push(`collector reports measurementReady false or missing: ${[...notReady].join(', ')}`);
  return {planId, runId, start: run.start, end, usable: problems.length === 0, problems, series: seriesRows, files, comparisons};
}

// GH-51 AC-18: decides each registered comparison per judged series from the summaries of independent runs. Runs are
// taken in start order. An unusable run is left out with its problems; a run that started less than
// runs.minIntervalMinutes after the previous counted run ended, or one past runs.count, is left out with the reason. The
// registered conformance status is used for every run (passed true, failed false, unverified null). Thresholds are
// applied by gh51CandidateDecision; the summaries themselves are trusted as supplied, so they must come from
// summarizeGh51FormalRun over the published files.
export function decideGh51FormalCandidates({planBytes, summaries}) {
  const {planId, plan} = readPlan(planBytes);
  if (!Array.isArray(summaries)) throw new Error('Invalid summaries');
  const seen = new Set();
  for (const summary of summaries) {
    if (summary?.planId !== planId) throw new Error('A summary belongs to another plan');
    if (typeof summary.runId !== 'string' || seen.has(summary.runId)) throw new Error('Invalid or duplicate run');
    seen.add(summary.runId);
    if (!Number.isFinite(Date.parse(summary.start?.timestamp))) throw new Error('Invalid run start');
  }
  const ordered = summaries.toSorted((a, b) => Date.parse(a.start.timestamp) - Date.parse(b.start.timestamp));
  const excludedRuns = [];
  const counted = [];
  for (const summary of ordered) {
    if (summary.usable !== true) { excludedRuns.push({runId: summary.runId, reason: (summary.problems ?? []).join('; ') || 'not usable'}); continue; }
    const previous = counted.at(-1);
    // The interval runs from the end of the previous counted run (its last attempt) to the start of this one.
    const minutes = previous ? (Date.parse(summary.start.timestamp) - Date.parse(previous.end)) / 60000 : Infinity;
    if (!(minutes >= plan.runs.minIntervalMinutes)) {
      excludedRuns.push({runId: summary.runId, reason: `started ${Number(minutes.toFixed(1))} minutes after ${previous.runId} ended; the plan requires ${plan.runs.minIntervalMinutes}`});
    } else if (counted.length >= plan.runs.count) {
      excludedRuns.push({runId: summary.runId, reason: `the plan registers ${plan.runs.count} runs`});
    } else counted.push(summary);
  }
  const conformant = {passed: true, failed: false, unverified: null}[plan.conformance.status];
  const decisions = [];
  for (const series of plan.series.filter(item => plan.decision.series.includes(item.cache))) {
    for (const comparison of plan.comparisons) {
      const runs = counted.map(summary => {
        const row = summary.comparisons?.find(item => item.series === series.cache && item.baseline === comparison.baseline && item.candidate === comparison.candidate);
        if (!row) throw new Error(`Run ${summary.runId} has no summary for ${series.cache} ${comparison.candidate}`);
        const evidence = (summary.files ?? []).filter(file => new RegExp(`/${series.cache}-\\d+\\.jsonl$`).test(file.ref)).map(({ref, sha256: hash}) => ({ref, sha256: hash}));
        return {conformant, target: plan.decision.target, evidence, primary: row.primary, guards: row.guards};
      });
      const result = gh51CandidateDecision({planId, validTarget: series.validTarget, requiredRuns: plan.runs.count, comparison, groups: plan.groups,
        scope: {...plan.target, cache: series.cache, metric: comparison.primary.metric, unit: comparison.primary.unit},
        target: plan.decision.target, affectedTargets: plan.decision.affectedTargets}, runs);
      decisions.push({series: series.cache, baseline: comparison.baseline, candidate: comparison.candidate, decision: result.decision, reasons: result.reasons,
        runs: counted.map(summary => summary.runId), conformance: plan.conformance.status, detail: result});
    }
  }
  return {planId, decisions, excludedRuns};
}

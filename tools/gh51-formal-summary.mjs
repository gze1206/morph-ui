import {createHash} from 'node:crypto';
import {lstat, readFile} from 'node:fs/promises';
import {join} from 'node:path';
import {classifyGh51FormalAttempt, gh51FormalValidityRule, gh51SideCostMetric, verifyGh51FormalPlan} from './gh51-formal.mjs';
import {verifyGh51RegistrationEvidence} from './gh51-registration.mjs';
import {gh51BlockOrder, gh51BlockProgress, gh51CandidateDecision, gh51PairedSummary, gh51SideCostCap, percentiles, readGh51RawSamples} from './phase2-benchmark.mjs';

const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
const exists = async path => { try { await lstat(path); return true; } catch (error) { if (error.code === 'ENOENT') return false; throw error; } };
const flip = direction => direction === 'lower-is-better' ? 'higher-is-better' : 'lower-is-better';
// JSON with object keys sorted, so two values compare by content and not by key order.
const canonical = value => JSON.stringify(value, (key, item) => item && typeof item === 'object' && !Array.isArray(item) ?
  Object.fromEntries(Object.keys(item).sort().map(name => [name, item[name]])) : item);
const validRef = ref => typeof ref === 'string' && ref.startsWith('docs/benchmarks/gh-51/') &&
  ref.split('/').every(part => part && part !== '.' && part !== '..' && /^[A-Za-z0-9._-]+$/.test(part));

// GH-51 AC-3: a group's read-ms + parse-ms in one attempt's process records, or null when the collector did not report
// both as finite non-negative numbers.
function sideCostValue(evidence, group) {
  const record = evidence.processRecords?.find(item => item?.group === group);
  let metrics;
  try { metrics = JSON.parse(Buffer.from(record.stdoutBase64, 'base64').toString('utf8')).metrics; } catch { return null; }
  const [read, parse] = [metrics?.['read-ms'], metrics?.['parse-ms']];
  return [read, parse].every(value => Number.isFinite(value) && value >= 0) ? read + parse : null;
}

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

// GH-51 AC-13 AC-16: applies gh51-formal-v1 again to the process records in the evidence and requires the same validity,
// reasons, samples, collector readiness and stop as recorded, so evidence and samples edited together are refused. An
// attempt recorded as interrupted or withheld has no process records; it must be invalid with no measured value.
// Returns the recomputed readiness (null for an interrupted or withheld attempt).
function recomputeAttempt(plan, series, attempt, evidence, samples, name) {
  if (evidence.interrupted === true || evidence.withheld === true) {
    const status = evidence.interrupted === true ? 'missing' : 'failed';
    if (evidence.interrupted === evidence.withheld || evidence.blockValid !== false || !Array.isArray(evidence.processRecords) || evidence.processRecords.length ||
        samples.some(sample => sample.status !== status || sample.value !== null)) throw new Error(`Attempt evidence of ${name} does not match its process records`);
    return null;
  }
  let result;
  try {
    result = classifyGh51FormalAttempt(plan, series, attempt, {processRecords: evidence.processRecords, isolation: evidence.isolation,
      isolationAfter: evidence.isolationAfter, fixedAfter: evidence.fixedAfter});
  } catch { throw new Error(`Attempt evidence of ${name} does not match its process records`); }
  const recorded = {blockValid: evidence.blockValid, invalidReasons: evidence.invalidReasons, collectors: evidence.collectors, readiness: evidence.readiness,
    stop: evidence.stop ?? null, samples};
  const computed = {blockValid: result.blockValid, invalidReasons: result.invalidReasons, collectors: result.collectors, readiness: result.readiness,
    stop: result.stop, samples: result.samples};
  if (canonical(recorded) !== canonical(computed)) throw new Error(`Attempt evidence of ${name} does not match its process records`);
  return result.readiness;
}

// GH-51 AC-17: summarizes one formal run directory as runGh51FormalRun leaves it. Every attempt file is read with its
// hash and its process evidence, which must agree with the samples. Each series is summarized separately (sample counts,
// ceil(p x n) p50 and p95, paired differences) next to the registered comparison: the primary metric in its own
// direction and each guardrail as a regression (direction flipped, so the difference is candidate minus baseline for a
// lower-is-better metric). Problems that keep the run out of a decision make `usable` false; they are listed, not thrown:
// registration not verified against `freeze` and the GitHub evidence in run.json, a plan without a fixed section, fixed
// section not applied, public path check off, run.stopped.json or run.lock present, a series that did not finish, an
// attempt started without a record or without its end time, a valid attempt that is not ready for measurement (its
// recomputed readiness: compareWrapperGroups pass for wrappers, every collector's measurementReady for other workloads). Each attempt is recomputed from its process records (recomputeAttempt). `files` names run.json,
// run.stopped.json when present and every attempt file with its hash. The run's end is the latest endedAt of its attempts.
export async function summarizeGh51FormalRun({planBytes, freeze, runDir, runRef}) {
  const {planId, plan} = readPlan(planBytes);
  if (!validRef(runRef)) throw new Error('Invalid run reference');
  let run;
  let runBytes;
  try { runBytes = await readFile(join(runDir, 'run.json')); run = JSON.parse(runBytes.toString('utf8')); } catch { throw new Error('Missing or invalid run.json'); }
  if (run?.start?.planId !== planId) throw new Error('The run belongs to another plan');
  const runId = run.runId;
  if (typeof runId !== 'string' || !/^formal-[A-Za-z0-9._-]+$/.test(runId)) throw new Error('Invalid formal run ID');
  if (!plan.runs.ids.includes(runId)) throw new Error(`Run ${runId} is not registered in the plan`);
  const startTime = Date.parse(run.start.timestamp);
  if (typeof run.start.timestamp !== 'string' || !Number.isFinite(startTime)) throw new Error('Invalid run start');

  const problems = [];
  // The registration is checked again here: the GitHub responses kept in run.json must prove the record for `freeze`,
  // which must name this plan and precede the start (verifyGh51RegistrationEvidence). The flag alone is not believed.
  if (run.registration?.authenticated !== true) problems.push('registration not authenticated');
  else {
    const {authenticated, ...evidence} = run.registration;
    try { await verifyGh51RegistrationEvidence(planBytes, freeze, run.start, evidence); }
    catch (error) { problems.push(`registration evidence not verified: ${error.message}`); }
  }
  if (!plan.fixed) problems.push('plan has no fixed section');
  else if (run.fixed?.applied !== true) problems.push('fixed section not applied');
  if (run.publicCheck?.applied !== true) problems.push('public path check not applied');
  const files = [{ref: `${runRef}/run.json`, sha256: sha256(runBytes)}];
  const stopFile = join(runDir, 'run.stopped.json');
  if (await exists(stopFile)) {
    const stopBytes = await readFile(stopFile);
    files.push({ref: `${runRef}/run.stopped.json`, sha256: sha256(stopBytes)});
    let stop;
    try { stop = JSON.parse(stopBytes.toString('utf8')); } catch { stop = null; }
    problems.push(`run stopped: ${typeof stop?.reason === 'string' ? stop.reason : 'unreadable run.stopped.json'}`);
  }
  if (await exists(join(runDir, 'run.lock'))) problems.push('run.lock present: an invocation is running or ended without removing it');
  let end = null;
  const notReady = new Map();

  const seriesRows = [];
  const comparisons = [];
  const header = {planId, runId};
  // GH-51 AC-3: side-cost values per series and group, so a cap can be judged on the series it names.
  const sideValuesBySeries = Object.fromEntries(plan.series.map(series => [series.cache, Object.fromEntries(plan.groups.map(group => [group, []]))]));
  for (const series of plan.series) {
    const validity = [];
    const samples = [];
    const sideValues = sideValuesBySeries[series.cache];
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
      const readiness = recomputeAttempt(plan, series, attempt, evidence, raw.samples, name);
      if (typeof evidence.endedAt !== 'string' || !Number.isFinite(Date.parse(evidence.endedAt))) problems.push(`attempt ${name} has no end time`);
      else if (end === null || Date.parse(evidence.endedAt) > Date.parse(end)) end = evidence.endedAt;
      if (evidence.blockValid && readiness?.ready !== true) {
        const key = `${readiness?.method} ${readiness?.status}`;
        notReady.set(key, [...notReady.get(key) ?? [], name]);
      }
      validity.push(evidence.blockValid);
      samples.push(...raw.samples);
      if (evidence.blockValid) {
        for (const group of plan.groups) { const side = sideCostValue(evidence, group); if (side !== null) sideValues[group].push(side); }
      }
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
  // GH-51 AC-3: the registered side cost of the candidate over the valid attempts of the cap's series that report it
  // (the cold series in a formal plan), the same for every row of the comparison.
  for (const row of comparisons) {
    const cap = gh51SideCostCap(row.criteria);
    if (cap) row.sideCost = {planId, runId, scope: {...plan.target, cache: cap.cache}, group: cap.group, metric: gh51SideCostMetric, unit: 'ms',
      stats: percentiles(sideValuesBySeries[cap.cache][cap.group])};
  }
  for (const [key, names] of notReady) problems.push(`valid attempts not ready for measurement: ${key} in ${names.join(', ')}`);
  return {planId, runId, start: run.start, end, usable: problems.length === 0, problems, series: seriesRows, files, comparisons};
}

// GH-51 AC-18: decides each registered comparison per judged series from the summaries of the registered runs. Every
// summary must name a run in runs.ids; a registered run without a summary is listed in missingRuns, and with fewer
// counted runs than runs.count the decision has insufficient evidence. Runs are taken in start order. An unusable run is
// left out with its problems. A run that started less than runs.minIntervalMinutes after the run before it ended is left
// out with the reason; the run before is the one that started just before, counted or not, since it ran on the same host
// either way, and a run before without an end time leaves the next run out. The registered conformance status is used for
// every run (passed true, failed false, unverified null); the conformance evidence files themselves are not read here.
// Thresholds are applied by gh51CandidateDecision. The summaries are trusted as supplied, so they must come from
// summarizeGh51FormalRun over the published files. `files` names every file of every counted run.
export function decideGh51FormalCandidates({planBytes, summaries}) {
  const {planId, plan} = readPlan(planBytes);
  if (!Array.isArray(summaries)) throw new Error('Invalid summaries');
  const seen = new Set();
  for (const summary of summaries) {
    if (summary?.planId !== planId) throw new Error('A summary belongs to another plan');
    if (typeof summary.runId !== 'string' || seen.has(summary.runId)) throw new Error('Invalid or duplicate run');
    if (!plan.runs.ids.includes(summary.runId)) throw new Error(`Run ${summary.runId} is not registered in the plan`);
    seen.add(summary.runId);
    if (!Number.isFinite(Date.parse(summary.start?.timestamp))) throw new Error('Invalid run start');
  }
  const missingRuns = plan.runs.ids.filter(id => !seen.has(id));
  const ordered = summaries.toSorted((a, b) => Date.parse(a.start.timestamp) - Date.parse(b.start.timestamp));
  const excludedRuns = [];
  const counted = [];
  for (const [index, summary] of ordered.entries()) {
    const previous = ordered[index - 1];
    const previousEnd = previous ? Date.parse(previous.end) : NaN;
    const minutes = previous ? (Date.parse(summary.start.timestamp) - previousEnd) / 60000 : Infinity;
    if (summary.usable !== true) excludedRuns.push({runId: summary.runId, reason: (summary.problems ?? []).join('; ') || 'not usable'});
    else if (previous && !Number.isFinite(previousEnd)) excludedRuns.push({runId: summary.runId, reason: `started after ${previous.runId}, which has no end time`});
    else if (!(minutes >= plan.runs.minIntervalMinutes)) {
      excludedRuns.push({runId: summary.runId, reason: `started ${Number(minutes.toFixed(1))} minutes after ${previous.runId} ended; the plan requires ${plan.runs.minIntervalMinutes}`});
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
        return {conformant, target: plan.decision.target, evidence, primary: row.primary, guards: row.guards,
          // A row without a cap must carry no side cost; handing it on lets the decision refuse it.
          ...(gh51SideCostCap(comparison) ? {sideCost: row.sideCost ?? null} : Object.hasOwn(row, 'sideCost') ? {sideCost: row.sideCost} : {})};
      });
      // The side cost is judged on the series its cap names, with that series' valid target and attempt bound.
      const sideCache = gh51SideCostCap(comparison)?.cache;
      const sideSeries = sideCache && sideCache !== series.cache ? plan.series.find(item => item.cache === sideCache) : null;
      const result = gh51CandidateDecision({planId, validTarget: series.validTarget, requiredRuns: plan.runs.count, comparison, groups: plan.groups,
        ...(sideSeries ? {sideCostSeries: {cache: sideSeries.cache, validTarget: sideSeries.validTarget, maxAttempts: sideSeries.maxAttempts}} : {}),
        scope: {...plan.target, cache: series.cache, metric: comparison.primary.metric, unit: comparison.primary.unit},
        target: plan.decision.target, affectedTargets: plan.decision.affectedTargets}, runs);
      decisions.push({series: series.cache, baseline: comparison.baseline, candidate: comparison.candidate, decision: result.decision, reasons: result.reasons,
        runs: counted.map(summary => summary.runId), conformance: plan.conformance.status, detail: result});
    }
  }
  return {planId, decisions, excludedRuns, missingRuns, files: counted.map(summary => ({runId: summary.runId, files: summary.files}))};
}

import {createHash} from 'node:crypto';
import {readdir, readFile} from 'node:fs/promises';
import {join} from 'node:path';
import {percentiles} from './phase2-benchmark.mjs';

// GH-51 AC-13 AC-15: the rules that turn the warm pilot into candidate values for the formal plan. They are fixed (and
// published) before the pilot runs, so the pilot's results choose the values only through them.
//
// - primary, guards: the candidate primary metric and the guardrails with the statistic each is judged by.
// - validTarget: the formal valid-attempt target the noise boundary is sized for.
// - floorMs: the smallest boundary, twice the collector's observed timer step (about 0.005 ms).
// - noise: 2 x 1.2533 x robust SD / sqrt(validTarget), the half-width of an approximate 95 % interval of the p50 of
//   validTarget paired differences; robust SD is 1.4826 x the median absolute deviation of the pilot's differences.
// - gainShare: the minimum gain is at least this share of the baseline p50 (a smaller gain is not worth a pass).
// - guardShare: a guardrail may regress by this share of the baseline p50 of that metric (or the noise boundary).
// - warm-up: the first iteration from which every group's p50 of every judged metric stays within
//   max(floorMs, warmupShare x tail p50) of the p50 of the last tailIterations iterations (iteration 0 excluded).
// - sideCostCapMs: MorphUI input read and parse (p50) must fit in one 60 Hz frame.
// - attempts: maxAttempts is the larger of maxAttemptsFloor and validTarget x attemptMargin / (1 - unusable rate);
//   with half or more of the pilot blocks unusable no limit is proposed.
export const gh51WarmPilotRules = Object.freeze({
  primary: 'frame-ms',
  guards: Object.freeze([Object.freeze({metric: 'prepare-ms', statistic: 'p50'}), Object.freeze({metric: 'first-draw-ms', statistic: 'p95'})]),
  validTarget: 30, floorMs: 0.01, gainShare: 0.05, guardShare: 0.10, warmupShare: 0.05, tailIterations: 10,
  sideCostCapMs: 16.7, maxAttemptsFloor: 48, attemptMargin: 1.25,
});

const ceil3 = value => Math.ceil(value * 1000 - 1e-9) / 1000;
const median = values => percentiles(values).p50;
function robustSd(values) {
  if (!values.length) return null;
  const center = median(values);
  return 1.4826 * median(values.map(value => Math.abs(value - center)));
}

// `blocks`: [{block, outputs: {group: collector output or null}}]. A block counts only when every group has an output.
// Iteration i < warmup is warmupTrace[i]; iteration warmup is the recorded measurement. Iteration 0 is the first
// measurement in a fresh browser process, the cold series; the recorded measurement is the warm series.
export function summarizeGh51WarmPilot({plan, blocks, rules = gh51WarmPilotRules}) {
  const {groups, warmup} = plan;
  if (!Number.isSafeInteger(warmup) || warmup < 1) throw new Error('Warm pilot plan has no warm-up count');
  const usable = blocks.filter(block => groups.every(group => block.outputs?.[group]));
  for (const block of usable) {
    for (const group of groups) {
      const trace = block.outputs[group].warmupTrace;
      if (!Array.isArray(trace) || trace.length !== warmup) throw new Error(`Block ${block.block} ${group}: warm-up trace does not match the plan`);
    }
  }
  const value = (block, group, iteration, metric) => {
    const output = block.outputs[group];
    const metrics = iteration < warmup ? output.warmupTrace[iteration] : output.metrics;
    return metrics?.[metric];
  };
  const judged = [rules.primary, ...rules.guards.map(guard => guard.metric)];
  const iterations = Object.fromEntries(groups.map(group => [group, Object.fromEntries(judged.map(metric => [metric,
    Array.from({length: warmup + 1}, (_, i) => percentiles(usable.map(block => value(block, group, i, metric)).filter(Number.isFinite)))]))]));

  // Warm-up: the first iteration (from 1) after which every p50 stays near the tail p50.
  const tailStart = Math.max(1, warmup + 1 - rules.tailIterations);
  let warmupCandidate = null;
  for (let from = 1; from <= warmup && warmupCandidate === null; from++) {
    const settled = groups.every(group => judged.every(metric => {
      const tail = median(usable.flatMap(block => Array.from({length: warmup + 1 - tailStart}, (_, k) => value(block, group, tailStart + k, metric))).filter(Number.isFinite));
      if (tail === null) return false;
      const tolerance = Math.max(rules.floorMs, rules.warmupShare * Math.abs(tail));
      return iterations[group][metric].slice(from).every(stat => stat.p50 !== null && Math.abs(stat.p50 - tail) <= tolerance);
    }));
    if (settled) warmupCandidate = from;
  }

  const noise = differences => ceil3(Math.max(rules.floorMs, 2 * 1.2533 * (robustSd(differences) ?? 0) / Math.sqrt(rules.validTarget)));
  const series = Object.fromEntries([['cold', 0], ['warm', warmup]].map(([name, iteration]) => {
    const values = (group, metric) => usable.map(block => value(block, group, iteration, metric));
    const comparisons = plan.summary.comparisons.map(({baseline, candidate}) => {
      const baselinePrimary = values(baseline, rules.primary);
      // Gain for a lower-is-better metric: baseline minus candidate.
      const gains = baselinePrimary.map((v, k) => v - values(candidate, rules.primary)[k]);
      const primaryNoise = noise(gains);
      const baselineP50 = median(baselinePrimary);
      const primary = {metric: rules.primary, n: gains.length, difference: percentiles(gains), robustSd: robustSd(gains), noise: primaryNoise,
        minimumGain: ceil3(Math.max(primaryNoise, rules.gainShare * baselineP50)), maxRegression: primaryNoise, baselineP50};
      const guards = rules.guards.map(({metric, statistic}) => {
        const baselineValues = values(baseline, metric);
        // Regression: candidate minus baseline.
        const regressions = values(candidate, metric).map((v, k) => v - baselineValues[k]);
        const guardNoise = noise(regressions);
        const guardBaseline = median(baselineValues);
        const maxRegression = ceil3(Math.max(guardNoise, rules.guardShare * guardBaseline));
        const stats = percentiles(regressions);
        const withoutTop = percentiles(regressions.toSorted((a, b) => a - b).slice(0, -1));
        const p95Sensitivity = stats.p95 === null || withoutTop.p95 === null ? null : stats.p95 - withoutTop.p95;
        // A p95 guard whose value moves by more than its limit when one block is dropped is judged by p50 instead.
        const recommendedStatistic = statistic === 'p95' && (p95Sensitivity === null || p95Sensitivity > maxRegression) ? 'p50' : statistic;
        return {metric, statistic, n: regressions.length, regression: stats, robustSd: robustSd(regressions), noise: guardNoise, maxRegression,
          baselineP50: guardBaseline, p95Sensitivity, recommendedStatistic};
      });
      return {baseline, candidate, primary, guards};
    });
    // GH-51 AC-3: the MorphUI groups' input read and parse, a side cost against the manual group.
    const sideCost = Object.fromEntries(groups.filter(group => usable.some(block => Number.isFinite(value(block, group, iteration, 'read-ms')))).map(group => {
      const stats = percentiles(usable.map(block => value(block, group, iteration, 'read-ms') + value(block, group, iteration, 'parse-ms')).filter(Number.isFinite));
      return [group, {...stats, cap: rules.sideCostCapMs, withinCap: stats.p50 !== null && stats.p50 <= rules.sideCostCapMs}];
    }));
    return [name, {iteration, comparisons, sideCost}];
  }));

  const invalidRate = blocks.length ? (blocks.length - usable.length) / blocks.length : 1;
  const maxAttempts = invalidRate >= 0.5 ? null :
    Math.max(rules.maxAttemptsFloor, Math.ceil(rules.validTarget * rules.attemptMargin / (1 - invalidRate)));
  return {warmup, blocks: blocks.length, usableBlocks: usable.length, invalidRate, rules, iterations, series,
    candidates: {warmup: warmupCandidate, validTarget: rules.validTarget, maxAttempts}};
}

// Reads `block-<k>.jsonl.processes.json` from a warm pilot run directory: every file must belong to the plan and one
// run, and name its own block. An output is the collector's JSON for a process that ended `ok`, otherwise null.
export async function readGh51WarmPilotBlocks(planBytes, dir) {
  const planId = createHash('sha256').update(planBytes).digest('hex');
  const plan = JSON.parse(Buffer.from(planBytes).toString('utf8'));
  const names = (await readdir(dir)).filter(name => /^block-\d+\.jsonl\.processes\.json$/.test(name));
  const blocks = [];
  let runId = null;
  for (const name of names) {
    const index = Number(name.match(/^block-(\d+)/)[1]);
    const evidence = JSON.parse(await readFile(join(dir, name), 'utf8'));
    if (evidence?.start?.planId !== planId) throw new Error(`${name} belongs to another plan`);
    if (runId !== null && evidence.runId !== runId) throw new Error(`${name} belongs to another run`);
    runId = evidence.runId;
    if (evidence.blockIndex !== index) throw new Error(`${name} names block ${evidence.blockIndex}`);
    const outputs = Object.fromEntries(plan.groups.map(group => [group, null]));
    for (const record of evidence.processRecords ?? []) {
      if (record?.status !== 'ok' || !plan.groups.includes(record.group)) continue;
      try { outputs[record.group] = JSON.parse(Buffer.from(record.stdoutBase64, 'base64').toString('utf8')); } catch { outputs[record.group] = null; }
    }
    blocks.push({block: index, outputs});
  }
  return blocks.sort((a, b) => a.block - b.block);
}

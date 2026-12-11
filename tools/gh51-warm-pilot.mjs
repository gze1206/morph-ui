import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import {readFile} from 'node:fs/promises';
import {resolve} from 'node:path';
import {percentiles, verifyGh51CleanSource} from './phase2-benchmark.mjs';
import {gh51BlockProblems, readGh51BlockEvidence} from './gh51-summary.mjs';
import {currentGh51Privacy, describeGh51Findings, gh51PublicFindings} from './gh51-public.mjs';

// GH-51 AC-13 AC-15: the rules that turn the warm pilot into candidate values for the formal plan. They are fixed (and
// published) before the pilot runs, and a warm pilot plan carries them, so the plan ID covers them; the summary uses the
// plan's rules only. Every p50 and median here is the nearest-rank p50 the judgment uses (the lower middle value when n
// is even).
//
// - primary, guards: the candidate primary metric and the guardrails with the statistic each is judged by.
// - validTarget: the formal valid-attempt target the noise boundary is sized for.
// - floorMs: the smallest boundary, two steps of the performance.now() clock of the collector page. The page is cross-origin
//   isolated, where High Resolution Time coarsens the clock to 5 µs (Edge 158 measured 0.005 ms,
//   docs/benchmarks/gh-51/timer-step-2026-12-12.json).
// - noise: 2 x 1.2533 x robust SD / sqrt(validTarget), the half-width of an approximate 95 % interval of the p50 of
//   validTarget paired differences; robust SD is 1.4826 x the median absolute deviation of the pilot's differences.
// - gainShare (policy): the minimum gain is at least this share of the baseline p50.
// - guardShare (policy): a guardrail may regress by this share of the baseline p50 of that metric (or the noise boundary).
// - warmupPolicy (policy): the warm-up count. The candidate values are those of this iteration (the settled series), and
//   the plan must reach it. It was set to 60 on 2026-12-12 after two pilots (pilot-20261212w, 30 warm-ups, and
//   pilot-20261212w60, 60 warm-ups) found no count by the search below: each time a different group and metric drifted
//   over the limit, so the limit reads as narrower than the sampling noise of the tail halves. With warmupPolicy the
//   search and the tail check below are diagnostics only (settle.firstSettled, settle.converged; settle.gating false).
//   Rules without warmupPolicy (plans registered before) use the search as the count, gated by the tail.
// - warm-up search: the first iteration from 1, before the tail, from which every group's p50 of every judged metric stays within
//   max(floorMs, warmupShare x tail p50) of the tail p50; the tail is the last tailIterations iterations (iteration 0
//   excluded). The tail must not drift: the p50 of its second half may differ from the p50 of its first half by at most
//   max(trendFloorMs, trendShare x that tolerance). warmupShare and trendShare are policy values. trendFloorMs is two
//   clock steps, as floorMs: a p50 of quantized durations can move by one step, so a difference of two such p50s by two.
//   It was added on 2026-12-12 after the pilot pilot-20261212w found no candidate; a plan registered before (its rules
//   have no trendFloorMs) keeps the limit trendShare x tolerance it registered.
// - sideCostCapMs: MorphUI input read and parse (p50) must fit in one 60 Hz frame.
// - attempts: maxAttempts is the larger of maxAttemptsFloor and validTarget x attemptMargin / (1 - unusable rate);
//   with half or more of the planned blocks unusable no limit is proposed. attemptMargin is a policy value.
export const gh51WarmPilotRules = Object.freeze({
  primary: 'frame-ms',
  guards: Object.freeze([Object.freeze({metric: 'prepare-ms', statistic: 'p50'}), Object.freeze({metric: 'first-draw-ms', statistic: 'p95'})]),
  validTarget: 30, floorMs: 0.01, gainShare: 0.05, guardShare: 0.10, warmupPolicy: 60, warmupShare: 0.05, trendShare: 0.25, trendFloorMs: 0.01, tailIterations: 10,
  sideCostCapMs: 16.7, maxAttemptsFloor: 48, attemptMargin: 1.25,
});
// The rules as they appear in a plan.
export const gh51WarmPilotPlanRules = () => JSON.parse(JSON.stringify(gh51WarmPilotRules));

const ceil3 = value => Math.ceil(value * 1000 - 1e-9) / 1000;
const median = values => percentiles(values).p50;
function robustSd(values) {
  if (!values.length) return null;
  const center = median(values);
  return 1.4826 * median(values.map(value => Math.abs(value - center)));
}

// Why a block cannot be used: problems from its evidence, then per group a missing output, another warm-up count or
// trace, or the first judged metric value that is not a finite non-negative number.
function blockReasons(block, {groups, warmup}, judged) {
  const reasons = [...block.problems];
  for (const group of groups) {
    const output = block.outputs?.[group];
    if (!output) { reasons.push(`${group}: no output`); continue; }
    if (output.warmup !== warmup) { reasons.push(`${group}: warm-up count ${output.warmup} does not match the plan`); continue; }
    if (!Array.isArray(output.warmupTrace) || output.warmupTrace.length !== warmup) { reasons.push(`${group}: warm-up trace does not match the plan`); continue; }
    const bad = Array.from({length: warmup + 1}, (_, i) => i).flatMap(i => judged.map(metric => [i, metric]))
      .find(([i, metric]) => { const value = (i < warmup ? output.warmupTrace[i] : output.metrics)?.[metric]; return !(Number.isFinite(value) && value >= 0); });
    if (bad) reasons.push(`${group}: no valid ${bad[1]} at iteration ${bad[0]}`);
  }
  return reasons;
}

// `blocks`: [{block, problems, outputs: {group: collector output or null}}], at most one per planned block. A planned
// block without a record, or with any reason above, is unusable and counts toward the unusable rate.
// Iteration i < warmup is warmupTrace[i]; iteration warmup is the recorded measurement. Iteration 0 is the first
// measurement in a fresh browser process, the cold series; the recorded measurement is the warm series. The candidate
// thresholds are taken at the candidate warm-up count (the settled series), the iteration a formal plan with that count
// would record.
export function summarizeGh51WarmPilot({plan, blocks}) {
  const {groups, warmup, rules} = plan;
  if (!rules || typeof rules !== 'object') throw new Error('Warm pilot plan has no registered rules');
  if (!Number.isSafeInteger(warmup) || warmup < 1) throw new Error('Warm pilot plan has no warm-up count');
  const policy = rules.warmupPolicy;
  if (policy !== undefined && !(Number.isSafeInteger(policy) && policy >= 1 && policy <= warmup)) {
    throw new Error(`Warm pilot plan does not reach its policy warm-up count ${policy}`);
  }
  const attempts = plan.summary?.attempts;
  if (!Number.isSafeInteger(attempts) || attempts < 1) throw new Error('Warm pilot plan has no block count');
  if (!Array.isArray(blocks) || !blocks.length) throw new Error('Warm pilot has no block records');
  const byIndex = new Map();
  for (const block of blocks) {
    if (!Number.isSafeInteger(block?.block) || block.block < 0 || block.block >= attempts) throw new Error(`Block ${block?.block} is outside the plan`);
    if (byIndex.has(block.block)) throw new Error(`Block ${block.block} is recorded twice`);
    if (!Array.isArray(block.problems)) throw new Error(`Block ${block.block} has no problem list`);
    byIndex.set(block.block, block);
  }
  const judged = [rules.primary, ...rules.guards.map(guard => guard.metric)];
  const blockStatus = Array.from({length: attempts}, (_, index) => {
    const block = byIndex.get(index);
    const reasons = block ? blockReasons(block, plan, judged) : ['no block record'];
    return {block: index, usable: reasons.length === 0, reasons};
  });
  const usable = blockStatus.filter(status => status.usable).map(status => byIndex.get(status.block));
  const invalidRate = (attempts - usable.length) / attempts;
  const maxAttempts = invalidRate >= 0.5 ? null :
    Math.max(rules.maxAttemptsFloor, Math.ceil(rules.validTarget * rules.attemptMargin / (1 - invalidRate)));
  const head = {warmup, attempts, usableBlocks: usable.length, invalidRate, rules, blockStatus};
  if (!usable.length) return {...head, iterations: null, settle: null, series: null, candidates: {warmup: null, validTarget: rules.validTarget, maxAttempts}};

  const value = (block, group, iteration, metric) => {
    const output = block.outputs[group];
    return (iteration < warmup ? output.warmupTrace[iteration] : output.metrics)?.[metric];
  };
  const iterations = Object.fromEntries(groups.map(group => [group, Object.fromEntries(judged.map(metric => [metric,
    Array.from({length: warmup + 1}, (_, i) => percentiles(usable.map(block => value(block, group, i, metric))))]))]));

  // Warm-up: the tail never includes iteration 0; the candidate must come before the tail, and the tail must not drift.
  const tailStart = Math.max(1, warmup + 1 - rules.tailIterations);
  const tailLength = warmup + 1 - tailStart;
  const pooled = (group, metric, from, to) => median(usable.flatMap(block => Array.from({length: to - from}, (_, k) => value(block, group, from + k, metric))));
  const half = tailStart + Math.floor(tailLength / 2);
  const tail = Object.fromEntries(groups.map(group => [group, Object.fromEntries(judged.map(metric => {
    const p50 = pooled(group, metric, tailStart, warmup + 1);
    const tolerance = Math.max(rules.floorMs, rules.warmupShare * Math.abs(p50));
    const drift = tailLength < 2 ? 0 : Math.abs(pooled(group, metric, half, warmup + 1) - pooled(group, metric, tailStart, half));
    const limit = Math.max(rules.trendFloorMs ?? 0, rules.trendShare * tolerance);
    return [metric, {p50, tolerance, drift, limit, steady: drift <= limit}];
  }))]));
  const converged = groups.every(group => judged.every(metric => tail[group][metric].steady));
  // The first iteration before the tail from which every value stays near the tail p50, whether or not the tail drifts.
  let firstSettled = null;
  for (let from = 1; from < tailStart && firstSettled === null; from++) {
    if (groups.every(group => judged.every(metric => iterations[group][metric].slice(from)
      .every(stat => Math.abs(stat.p50 - tail[group][metric].p50) <= tail[group][metric].tolerance)))) firstSettled = from;
  }
  // A policy count is the candidate whatever the tail does; without one the search is the candidate, gated by the tail.
  const gating = policy === undefined;
  const warmupCandidate = gating ? (converged ? firstSettled : null) : policy;

  const noise = differences => ceil3(Math.max(rules.floorMs, 2 * 1.2533 * (robustSd(differences) ?? 0) / Math.sqrt(rules.validTarget)));
  const seriesAt = iteration => {
    const values = (group, metric) => usable.map(block => value(block, group, iteration, metric));
    const comparisons = plan.summary.comparisons.map(({baseline, candidate}) => {
      const baselinePrimary = values(baseline, rules.primary);
      const candidatePrimary = values(candidate, rules.primary);
      // Gain for a lower-is-better metric: baseline minus candidate.
      const gains = baselinePrimary.map((v, k) => v - candidatePrimary[k]);
      const primaryNoise = noise(gains);
      const baselineP50 = median(baselinePrimary);
      const primary = {metric: rules.primary, n: gains.length, difference: percentiles(gains), robustSd: robustSd(gains), noise: primaryNoise,
        minimumGain: ceil3(Math.max(primaryNoise, rules.gainShare * baselineP50)), maxRegression: primaryNoise, baselineP50};
      const guards = rules.guards.map(({metric, statistic}) => {
        const baselineValues = values(baseline, metric);
        const candidateValues = values(candidate, metric);
        // Regression: candidate minus baseline.
        const regressions = candidateValues.map((v, k) => v - baselineValues[k]);
        const guardNoise = noise(regressions);
        const guardBaseline = median(baselineValues);
        const maxRegression = ceil3(Math.max(guardNoise, rules.guardShare * guardBaseline));
        const stats = percentiles(regressions);
        const withoutTop = percentiles(regressions.toSorted((a, b) => a - b).slice(0, -1));
        const p95Sensitivity = stats.p95 === null || withoutTop.p95 === null ? null : stats.p95 - withoutTop.p95;
        // A p95 guard whose value moves by more than its limit when one block is dropped, or that cannot be checked, is
        // judged by p50 instead.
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
    return {iteration, comparisons, sideCost};
  };
  const series = {cold: seriesAt(0), warm: seriesAt(warmup), settled: warmupCandidate === null ? null : seriesAt(warmupCandidate)};
  return {...head, iterations, settle: {tailStart, converged, tail, firstSettled, gating}, series,
    candidates: {warmup: warmupCandidate, validTarget: rules.validTarget, maxAttempts}};
}

// GH-51 AC-13: the files whose code computes the summary. The plan ID covers the rules' constants; these files carry the
// calculation, so the summary is made only with their content at the plan's source commit.
export const gh51WarmPilotSummarizerFiles = Object.freeze(['tools/gh51-warm-pilot.mjs', 'tools/summarize-gh51-warm-pilot.mjs',
  'tools/gh51-summary.mjs', 'tools/phase2-benchmark.mjs', 'tools/gh51-public.mjs']);

// Checks that `root` is a clean checkout whose summarizer files are byte for byte those of `planCommit` (HEAD may be a
// later commit, such as the one that adds the plan file). Returns the commit the summary is made at.
export function verifyGh51WarmPilotSummarizer(root, planCommit) {
  if (typeof planCommit !== 'string' || !/^[a-f0-9]{40}$/.test(planCommit)) throw new Error('Plan names no source commit');
  const env = Object.fromEntries(Object.entries(process.env).filter(([key]) => !key.toUpperCase().startsWith('GIT_')));
  const git = (...args) => execFileSync('git', args, {cwd: root, env, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe']}).trim();
  const head = git('rev-parse', '--verify', 'HEAD');
  verifyGh51CleanSource(root, head);
  try { git('cat-file', '-e', `${planCommit}^{commit}`); } catch { throw new Error('Plan source commit is not in this checkout'); }
  try { git('diff', '--quiet', planCommit, head, '--', ...gh51WarmPilotSummarizerFiles); } catch { throw new Error('The summary code differs from the plan source commit'); }
  return {commit: head, planCommit};
}

// The summary as committed to the public repository: refused if it names a private path, without repeating the path.
export function formatGh51WarmPilotSummary(summary, privacy = currentGh51Privacy()) {
  const text = JSON.stringify(summary, null, 2);
  const findings = gh51PublicFindings(text, privacy);
  if (findings.length) throw new Error(`Summary names a private path (${describeGh51Findings(findings)})`);
  return text;
}

const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
// Reads a warm pilot run from its manifest, the same form tools/summarize-gh51-run.mjs takes: each block file and its
// process evidence with the SHA-256 the run recorded. Both hashes must match, and the evidence must name the plan, the
// run and its block. A block whose evidence is not intact (gh51BlockProblems) or that is not a pilot block carries the
// problems. An output is the collector's JSON for a process that ended `ok`, otherwise null.
export async function readGh51WarmPilotBlocks({planBytes, runId, files}) {
  const planId = sha256(planBytes);
  if (!Array.isArray(files) || !files.length) throw new Error('Invalid block files');
  const seen = new Set();
  for (const file of files) {
    const keys = [file?.path, file?.processes?.path].filter(path => typeof path === 'string')
      .map(path => process.platform === 'win32' ? resolve(path).toLowerCase() : resolve(path));
    if (typeof file?.path !== 'string' || [...keys, file.sha256].some(key => seen.has(key))) throw new Error('Duplicate block file');
    for (const key of [...keys, file.sha256]) seen.add(key);
  }
  let plan = null;
  const blocks = [];
  for (const file of files) {
    if (sha256(await readFile(file.path)) !== file.sha256) throw new Error('Block file hash mismatch: ' + file.path);
    const evidence = await readGh51BlockEvidence(file, {planId, runId});
    plan ??= JSON.parse(Buffer.from(planBytes).toString('utf8'));
    const problems = gh51BlockProblems(evidence);
    if (evidence.pilot !== true) problems.push('not a pilot block');
    const outputs = Object.fromEntries(plan.groups.map(group => [group, null]));
    for (const record of evidence.processRecords ?? []) {
      if (record?.status !== 'ok' || !plan.groups.includes(record.group)) continue;
      try { outputs[record.group] = JSON.parse(Buffer.from(record.stdoutBase64, 'base64').toString('utf8')); } catch { outputs[record.group] = null; }
    }
    blocks.push({block: evidence.blockIndex, problems, outputs});
  }
  return blocks.sort((a, b) => a.block - b.block);
}

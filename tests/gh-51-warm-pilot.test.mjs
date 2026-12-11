import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {execFileSync, spawnSync} from 'node:child_process';
import {mkdir, mkdtemp, readFile, rm, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {fileURLToPath} from 'node:url';
import {buildGh51PilotPlan} from '../tools/gh51-pilot-plan.mjs';
import {runGh51PilotBlock} from '../tools/gh51-pilot.mjs';
import * as warmPilot from '../tools/gh51-warm-pilot.mjs';
const {gh51WarmPilotRules, readGh51WarmPilotBlocks, summarizeGh51WarmPilot} = warmPilot;
const formatGh51WarmPilotSummary = (...args) => warmPilot.formatGh51WarmPilotSummary(...args);
import {buildGh51JobRunner} from '../tools/gh51-job-build.mjs';

if (process.platform === 'win32') test.before(() => { buildGh51JobRunner(); });
const groups = ['pass-off', 'pass-on', 'manual-optimized'];
const runner = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
const privacy = {home: 'C:\\Users\\alice', user: 'alice'};
const planOptions = {commit: 'a'.repeat(40), node: 'C:\\gh51\\node\\node.exe', browser: 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
  playwright: 'C:\\gh51\\playwright-core\\index.mjs', inputs: [], external: [], host: {os: 'Windows_NT 10.0.26300 x64', cpu: 'CPU', runtime: 'node v22.24.0'},
  browserVersion: '158.0.4370.61', tools: 'playwright-core 1.0.0', timeoutMs: 60000, privacy};

// GH-51 AC-15: a warm pilot registers its warm-up count; each collector command names the workload and that count.
test('GH-51 AC-15: the pilot plan builder registers a warm series with its warm-up count', () => {
  const plan = JSON.parse(buildGh51PilotPlan({...planOptions, cache: 'warm', warmup: 60, attempts: 30}).toString('utf8'));
  assert.deepEqual([plan.kind, plan.cache, plan.warmup, plan.summary.attempts], ['pilot', 'warm', 60, 30]);
  // A warm pilot must reach the policy warm-up count (gh51WarmPilotRules.warmupPolicy, 60), the iteration it reports.
  assert.doesNotThrow(() => buildGh51PilotPlan({...planOptions, cache: 'warm', warmup: 61, attempts: 6}));
  // The rules that turn the pilot into candidate values are part of the plan, so the plan ID covers them.
  assert.deepEqual(plan.rules, JSON.parse(JSON.stringify(gh51WarmPilotRules)));
  for (const group of groups) {
    assert.deepEqual(plan.commands[group].args, ['runtimes/threejs/gh51-browser-runner.mjs', planOptions.browser, planOptions.playwright, '-', group, 'wrappers', '60']);
  }
  // The cold plan keeps its form: no warm-up field and five arguments.
  const cold = JSON.parse(buildGh51PilotPlan(planOptions).toString('utf8'));
  assert.deepEqual([cold.cache, Object.hasOwn(cold, 'warmup'), Object.hasOwn(cold, 'rules'), cold.commands['pass-on'].args.length], ['cold', false, false, 5]);
  for (const options of [{cache: 'warm'}, {cache: 'warm', warmup: 0}, {cache: 'warm', warmup: 1001}, {cache: 'warm', warmup: 10}, {cache: 'warm', warmup: 59}, {cache: 'warm', warmup: 2.5}, {cache: 'cold', warmup: 3}, {cache: 'hot'}]) {
    assert.throws(() => buildGh51PilotPlan({...planOptions, ...options}), /warm-up|cache/, JSON.stringify(options));
  }
});

// GH-51 AC-15: the runner records the metrics of every warm-up measurement before the recorded one, so a pilot can see
// where the values settle. The first warm-up measurement is the first in a fresh browser process.
test('GH-51 AC-15: the runner records each warm-up measurement', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'gh51-warm-trace-'));
  try {
    const fake = join(dir, 'playwright.mjs');
    await writeFile(fake, `let calls = 0;
      export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
        newPage: async () => ({goto: async () => {}, focus: async () => {}, keyboard: {press: async () => {}},
          evaluate: async (_, arg) => typeof arg === 'string' && arg.startsWith('focus:') ? null :
            {group: arg, workload: 'wrappers', metrics: {'frame-ms': 10 - calls, 'prepare-ms': 2}, logical: {big: 'x'.repeat(10)}, calls: calls++}})})};`);
    const run = args => {
      const result = spawnSync(process.execPath, [runner, 'unused', fake, '-', 'pass-on', ...args], {encoding: 'utf8', timeout: 30000});
      assert.equal(result.status, 0, result.stderr);
      return JSON.parse(result.stdout);
    };
    const warm = run(['wrappers', '3']);
    assert.deepEqual(warm.warmupTrace, [{'frame-ms': 10, 'prepare-ms': 2}, {'frame-ms': 9, 'prepare-ms': 2}, {'frame-ms': 8, 'prepare-ms': 2}]);
    assert.deepEqual([warm.metrics['frame-ms'], warm.warmup, warm.calls], [7, 3, 3]);
    assert.equal(Object.hasOwn(run(['wrappers', '0']), 'warmupTrace'), false);
  } finally { await rm(dir, {recursive: true, force: true}); }
});

// GH-51 AC-12 AC-15: the pilot block accepts a warm plan only with the registered warm-up count in every command, and its
// samples carry the warm series.
test('GH-51 AC-15: a warm pilot block runs the registered warm-up count and records warm samples', {timeout: 60000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-warm-block-'));
  try {
    const fake = join(root, 'fake-playwright.mjs');
    await writeFile(fake, `let calls = 0;
      export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
        newPage: async () => ({goto: async () => {}, focus: async () => {}, keyboard: {press: async () => {}},
          evaluate: async (_, group) => typeof group === 'string' && group.startsWith('focus:') ? null :
            {engine: 'threejs', workload: 'wrappers', stage: 'display', group, metrics: {'frame-ms': 5 - calls++}}})})};`);
    const target = {engine: 'threejs', workload: 'wrappers', stage: 'display'};
    const make = (plan, name) => {
      const bytes = Buffer.from(JSON.stringify({kind: 'pilot', target, groups, metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 20000, ...plan}));
      const planId = createHash('sha256').update(bytes).digest('hex');
      const freeze = {planId, commit: 'a'.repeat(40), planUrl: `https://github.com/gze1206/morph-ui/blob/${'a'.repeat(40)}/docs/benchmarks/gh-51/pilot.json`,
        recordUrl: 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456', timestamp: '2026-01-01T00:00:00Z'};
      return runGh51PilotBlock({planBytes: bytes, freeze, start: {planId, timestamp: '2026-01-01T00:00:01Z'}, runId: 'pilot-warm', blockIndex: 0, cwd: root, output: join(root, `${name}.jsonl`)});
    };
    const commands = warmup => Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: [runner, 'unused', fake, '-', group, 'wrappers', warmup]}]));
    const result = await make({cache: 'warm', warmup: 2, commands: commands('2')}, 'warm');
    assert.ok(result.samples.every(x => x.cache === 'warm' && x.status === 'excluded' && x.value === 3));
    const evidence = JSON.parse(await readFile(join(root, 'warm.jsonl.processes.json'), 'utf8'));
    const output = JSON.parse(Buffer.from(evidence.processRecords[0].stdoutBase64, 'base64').toString('utf8'));
    assert.deepEqual([output.warmup, output.warmupTrace], [2, [{'frame-ms': 5}, {'frame-ms': 4}]]);
    // The commands must carry the registered count; a cold plan takes no warm-up.
    await assert.rejects(make({cache: 'warm', warmup: 3, commands: commands('2')}, 'other'), /command/i);
    await assert.rejects(make({cache: 'warm', commands: commands('2')}, 'none'), /pilot plan/i);
    await assert.rejects(make({cache: 'cold', warmup: 2, commands: commands('2')}, 'cold'), /pilot plan/i);
    const coldCommands = Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: [runner, 'unused', fake, '-', group]}]));
    await assert.rejects(make({cache: 'warm', warmup: 2, commands: coldCommands}, 'short'), /command/i);
    // A cold plan's samples carry the cold series.
    const cold = await make({cache: 'cold', commands: coldCommands}, 'cold-ok');
    assert.ok(cold.samples.length && cold.samples.every(x => x.cache === 'cold'));
  } finally { await rm(root, {recursive: true, force: true}); }
});

// Six blocks, warm-up count 4 (iterations 0-3 are the warm-up trace, 4 is the recorded measurement). Every group's first
// iteration is 5 ms slower (frame) and 2 ms slower (prepare). Options: `late` keeps pass-on 1 ms slower at iteration 1;
// `slow` makes iterations below it as slow as iteration 0; `shift` adds to pass-on's frame before the recorded iteration;
// `warmup` changes the count.
const e = [0, 0.1, -0.1, 0.2, -0.2, 0];
const f = [0, 0.1, 0, -0.1, 0, 0];
const base = {'pass-off': {frame: 10, prepare: 3}, 'pass-on': {frame: 8, prepare: 3.2}, 'manual-optimized': {frame: 6, prepare: 1}};
function output(group, iteration, block, {late = false, slow = 1, shift = 0, warmup = 4, cold = true, relapse = null} = {}) {
  const first = cold && (iteration < slow || iteration === relapse);
  const frame = base[group].frame + (first ? 5 : 0) + (late && group === 'pass-on' && iteration === 1 ? 1 : 0) + e[block] + (group === 'pass-on' ? f[block] : 0) +
    (group === 'pass-on' && iteration < warmup ? shift : 0);
  const prepare = base[group].prepare + (first ? 2 : 0);
  return {'frame-ms': frame, 'prepare-ms': prepare, 'first-draw-ms': prepare + frame,
    ...(group === 'manual-optimized' ? {} : {'read-ms': 1, 'parse-ms': 0.5})};
}
function blocks(options = {}) {
  const warmup = options.warmup ?? 4;
  return e.map((_, block) => ({block, problems: [], outputs: Object.fromEntries(groups.map(group => [group, {group, warmup,
    warmupTrace: Array.from({length: warmup}, (_, i) => output(group, i, block, {...options, warmup})), metrics: output(group, warmup, block, {...options, warmup})}]))}));
}
const comparisons = [{baseline: 'pass-off', candidate: 'pass-on'}, {baseline: 'pass-off', candidate: 'manual-optimized'}];
// Rules without a policy warm-up count search for the count, as the rules of plans registered before the policy count did.
const {warmupPolicy: _policy, ...searchRules} = gh51WarmPilotRules;
const rules = {...searchRules, tailIterations: 2};
const plan = {groups, warmup: 4, rules, summary: {attempts: 6, comparisons}};
const summarize = (input, planOverride = {}) => summarizeGh51WarmPilot({plan: {...plan, ...planOverride}, blocks: input});

// GH-51 AC-13 AC-15: the candidate values come from the pilot by rules fixed before it runs and registered in the plan: the
// warm-up count where every group's p50 settles, a noise boundary from the spread of paired differences, a minimum gain
// and regression limits as the larger of the noise boundary and a share of the baseline, and the attempt limit from the
// pilot's unusable blocks.
test('GH-51 AC-15: the warm pilot summary derives the candidate values by the registered rules', () => {
  const summary = summarize(blocks());
  assert.deepEqual([summary.attempts, summary.usableBlocks, summary.invalidRate], [6, 6, 0]);
  assert.deepEqual(summary.blockStatus.map(x => x.usable), [true, true, true, true, true, true]);
  assert.deepEqual(summary.iterations['pass-off']['frame-ms'].map(x => x.p50), [15, 10, 10, 10, 10]);
  assert.deepEqual(summary.iterations['pass-off']['frame-ms'].map(x => x.n), [6, 6, 6, 6, 6]);
  assert.equal(summary.candidates.warmup, 1);
  assert.equal(summarize(blocks({late: true})).candidates.warmup, 2);
  const warm = summary.series.warm.comparisons.find(x => x.candidate === 'pass-on');
  assert.deepEqual([warm.primary.metric, warm.primary.n, warm.primary.difference.p50, warm.primary.robustSd], ['frame-ms', 6, 2, 0]);
  assert.deepEqual([warm.primary.noise, warm.primary.minimumGain, warm.primary.maxRegression, warm.primary.baselineP50], [0.01, 0.5, 0.01, 10]);
  const prepare = warm.guards.find(x => x.metric === 'prepare-ms');
  assert.deepEqual([prepare.statistic, prepare.noise, prepare.maxRegression], ['p50', 0.01, 0.3]);
  const firstDraw = warm.guards.find(x => x.metric === 'first-draw-ms');
  assert.deepEqual([firstDraw.statistic, firstDraw.maxRegression, firstDraw.recommendedStatistic], ['p95', 1.3, 'p95']);
  assert.ok(Math.abs(firstDraw.p95Sensitivity - 0.1) < 1e-9);
  // The cold series uses the first measurement of each process (iteration 0).
  const cold = summary.series.cold.comparisons.find(x => x.candidate === 'pass-on');
  assert.deepEqual([cold.primary.difference.p50, cold.primary.baselineP50, cold.primary.minimumGain], [2, 15, 0.75]);
  assert.deepEqual(summary.series.warm.sideCost['pass-on'], {n: 6, p50: 1.5, p95: 1.5, cap: 16.7, withinCap: true});
  assert.equal(Object.hasOwn(summary.series.warm.sideCost, 'manual-optimized'), false);
  assert.deepEqual([summary.candidates.validTarget, summary.candidates.maxAttempts], [30, 48]);
  // The tail never includes iteration 0, even when tailIterations reaches back to it: with one warm-up and a first
  // measurement far below the rest, the recorded iteration alone is the tail.
  const single = blocks().map(({block, outputs}) => ({block, problems: [], outputs: Object.fromEntries(groups.map(group => [group,
    {...outputs[group], warmup: 1, warmupTrace: [{'frame-ms': 1, 'prepare-ms': 1, 'first-draw-ms': 2}]}]))}));
  const singleSummary = summarize(single, {warmup: 1});
  assert.deepEqual([singleSummary.settle.tailStart, singleSummary.settle.tail['pass-off']['frame-ms'].p50], [1, 10]);
  // No iteration before the tail is left, so there is no warm-up candidate.
  assert.equal(singleSummary.candidates.warmup, null);
});

// GH-51 AC-13: the candidate thresholds come from the iteration the formal plan would record with the candidate warm-up
// count, not from the pilot's last iteration. The last iteration is reported beside them.
test('GH-51 AC-13: candidate thresholds are taken at the candidate warm-up count', () => {
  const summary = summarize(blocks({shift: 0.0625}));
  assert.equal(summary.candidates.warmup, 1);
  assert.equal(summary.series.settled.iteration, 1);
  assert.ok(Math.abs(summary.series.settled.comparisons[0].primary.difference.p50 - 1.9375) < 1e-9);
  assert.equal(summary.series.warm.comparisons[0].primary.difference.p50, 2);
  // Without a candidate warm-up there are no candidate thresholds.
  const unsettled = summarize(blocks({slow: 3}));
  assert.deepEqual([unsettled.candidates.warmup, unsettled.series.settled], [null, null]);
});

// GH-51 AC-13: the warm-up candidate is the first iteration from which every later iteration stays near the tail, it must
// come before the tail, and a tail that still drifts is not settled.
test('GH-51 AC-13: the warm-up rule refuses a late, relapsing or drifting series', () => {
  // Iteration 0 already settled: the search starts at 1.
  assert.equal(summarize(blocks({cold: false})).candidates.warmup, 1);
  // A relapse at iteration 2 moves the candidate past it.
  const relapse = summarize(blocks({warmup: 6, relapse: 2}), {warmup: 6});
  assert.equal(relapse.candidates.warmup, 3);
  // Settling only at the tail start is not settling before the tail.
  assert.equal(summarize(blocks({slow: 3})).candidates.warmup, null);
  // The frame grows 0.04 ms per iteration (12 % over 30 iterations): the tail drifts by 0.2 ms between its halves, under the
  // 0.55 ms warm-up tolerance but over a quarter of it, so there is no candidate.
  const drift = Array.from({length: 6}, (_, block) => ({block, problems: [], outputs: Object.fromEntries(groups.map(group => {
    const at = i => ({'frame-ms': 10 + 0.04 * i, 'prepare-ms': 3, 'first-draw-ms': 13 + 0.04 * i, 'read-ms': 1, 'parse-ms': 0.5});
    return [group, {group, warmup: 30, warmupTrace: Array.from({length: 30}, (_, i) => at(i)), metrics: at(30)}];
  }))}));
  const drifting = summarize(drift, {warmup: 30, rules: searchRules});
  assert.deepEqual([drifting.candidates.warmup, drifting.settle.converged], [null, false]);
  // A value near zero settles within the floor even though its share of the tail is tiny.
  const tiny = blocks();
  for (const block of tiny) {
    const out = block.outputs['manual-optimized'];
    [...out.warmupTrace, out.metrics].forEach((metrics, i) => { if (i > 0) metrics['prepare-ms'] = 0.002 + (i % 2 ? 0.002 : 0); });
  }
  assert.equal(summarize(tiny).candidates.warmup, 1);
});

// GH-51 AC-13 AC-15: every planned block is accounted for. A block that is missing, failed, carries a problem from its
// evidence, has another warm-up count or trace, or lacks a finite non-negative judged metric is unusable and counts
// toward the unusable rate; a block outside the plan is refused.
test('GH-51 AC-13: missing, failed and invalid blocks count as unusable', () => {
  const missing = summarize(blocks().slice(0, 4));
  assert.deepEqual([missing.usableBlocks, missing.invalidRate], [4, 2 / 6]);
  assert.deepEqual(missing.blockStatus[5], {block: 5, usable: false, reasons: ['no block record']});
  // 30 x 1.25 / (1 - 1/3) = 56.25.
  assert.equal(missing.candidates.maxAttempts, 57);
  assert.throws(() => summarize([...blocks(), {...blocks()[0], block: 6}]), /block/i);
  assert.throws(() => summarize([blocks()[0], blocks()[0]]), /block/i);
  assert.throws(() => summarize([]), /block/i);

  const bad = blocks();
  delete bad[0].outputs['pass-on'].metrics['frame-ms'];
  bad[1].outputs['manual-optimized'].warmupTrace[2]['prepare-ms'] = -1;
  bad[2].outputs['pass-off'].warmup = 3;
  bad[3].outputs['pass-on'].warmupTrace.pop();
  bad[4].problems = ['registration not authenticated'];
  bad[5].outputs['manual-optimized'] = null;
  const result = summarize(bad);
  assert.deepEqual([result.usableBlocks, result.series, result.candidates.maxAttempts], [0, null, null]);
  assert.deepEqual(result.blockStatus.map(x => x.reasons), [
    ['pass-on: no valid frame-ms at iteration 4'],
    ['manual-optimized: no valid prepare-ms at iteration 2'],
    ['pass-off: warm-up count 3 does not match the plan'],
    ['pass-on: warm-up trace does not match the plan'],
    ['registration not authenticated'],
    ['manual-optimized: no output'],
  ]);
  // One unusable block leaves the others: n drops and no value comes from the bad block.
  const one = blocks();
  one[0].outputs['pass-on'].metrics['frame-ms'] = Number.NaN;
  const oneSummary = summarize(one);
  assert.deepEqual([oneSummary.usableBlocks, oneSummary.series.warm.comparisons[0].primary.n], [5, 5]);
  assert.ok(Number.isFinite(oneSummary.series.warm.comparisons[0].primary.difference.p50));
});

test('GH-51 AC-13: the noise boundary, minimum gain, p95 check and side cost follow their rules at the edges', () => {
  // Gains [2, -0.1, 2, 0.1, 4, 4]: lower median 2, lower median absolute deviation 1.9, so
  // 2 x 1.2533 x 1.4826 x 1.9 / sqrt(30) = 1.289, rounded up to 1.29. It is above 5 % of the baseline, so it is the gain.
  const spread = blocks();
  spread[3].outputs['pass-on'].metrics['frame-ms'] += 2;
  spread[4].outputs['pass-on'].metrics['frame-ms'] -= 2;
  spread[1].outputs['pass-on'].metrics['frame-ms'] += 2;
  spread[5].outputs['pass-on'].metrics['frame-ms'] -= 2;
  const spreadPrimary = summarize(spread).series.warm.comparisons[0].primary;
  assert.deepEqual([spreadPrimary.noise, spreadPrimary.minimumGain], [1.29, 1.29]);
  // The spread is taken around the median, not the mean: one far block leaves it at zero.
  const far = blocks();
  far[0].outputs['pass-on'].metrics['frame-ms'] += 10;
  const farPrimary = summarize(far).series.warm.comparisons[0].primary;
  assert.ok(farPrimary.robustSd < 1e-9);
  assert.equal(farPrimary.noise, 0.01);
  // One block whose first draw regresses far more moves p95 by more than its limit: that guard is judged by p50.
  const outlier = blocks();
  outlier[0].outputs['pass-on'].metrics['first-draw-ms'] += 100;
  const outlierGuard = summarize(outlier).series.warm.comparisons[0].guards.find(x => x.metric === 'first-draw-ms');
  assert.deepEqual([outlierGuard.statistic, outlierGuard.recommendedStatistic], ['p95', 'p50']);
  // A p95 that moves by exactly its limit keeps p95; regressions [0, 0, 0, 0, 0.5, 0.75] against a 0.25 limit.
  const edge = (top) => {
    const input = blocks();
    input.forEach((block, k) => {
      block.outputs['pass-off'].metrics['first-draw-ms'] = 2;
      block.outputs['pass-on'].metrics['first-draw-ms'] = 2 + [0, 0, 0, 0, 0.5, top][k];
    });
    return summarize(input, {rules: {...rules, guardShare: 0.125}}).series.warm.comparisons[0].guards.find(x => x.metric === 'first-draw-ms');
  };
  assert.deepEqual([edge(0.75).maxRegression, edge(0.75).p95Sensitivity, edge(0.75).recommendedStatistic], [0.25, 0.25, 'p95']);
  assert.equal(edge(0.875).recommendedStatistic, 'p50');
  // With one usable block the sensitivity cannot be computed, and p50 is recommended.
  const lone = blocks();
  for (const k of [1, 2, 3, 4, 5]) lone[k].problems = ['registration not authenticated'];
  const loneGuard = summarize(lone).series.warm.comparisons[0].guards.find(x => x.metric === 'first-draw-ms');
  assert.deepEqual([loneGuard.p95Sensitivity, loneGuard.recommendedStatistic], [null, 'p50']);
  // Side cost at the cap is within it.
  assert.equal(summarize(blocks(), {rules: {...rules, sideCostCapMs: 1.5}}).series.warm.sideCost['pass-on'].withinCap, true);
  assert.equal(summarize(blocks(), {rules: {...rules, sideCostCapMs: 1.499}}).series.warm.sideCost['pass-on'].withinCap, false);
});

// GH-51 AC-13: the unusable-rate limit and the drift limit include their boundaries as written: half the blocks unusable
// proposes no attempt limit, and a drift equal to its limit is steady.
test('GH-51 AC-13: the attempt and drift rules hold at their boundaries', () => {
  const half = blocks();
  for (const k of [0, 1, 2]) half[k].problems = ['registration not authenticated'];
  assert.deepEqual([summarize(half).invalidRate, summarize(half).candidates.maxAttempts], [0.5, null]);
  // Every value 8 ms except the recorded frame (iteration 4), 8 + top. Tail p50 8, tolerance 0.125 x 8 = 1, drift limit 0.25.
  const flat = top => e.map((_, block) => ({block, problems: [], outputs: Object.fromEntries(groups.map(group => {
    const at = i => ({'frame-ms': i === 4 ? 8 + top : 8, 'prepare-ms': 8, 'first-draw-ms': 8, 'read-ms': 1, 'parse-ms': 0.5});
    return [group, {group, warmup: 4, warmupTrace: [0, 1, 2, 3].map(at), metrics: at(4)}];
  }))}));
  const shares = {rules: {...rules, warmupShare: 0.125, trendShare: 0.25}};
  assert.equal(summarize(flat(0.25), shares).candidates.warmup, 1);
  assert.equal(summarize(flat(0.375), shares).candidates.warmup, null);
});

// GH-51 AC-13: the drift limit has a floor of two timer steps (trendFloorMs). A quarter of a tolerance near its floor is
// under one step of the 5 µs timer of a cross-origin isolated page, which no tail can be held to.
test('GH-51 AC-13: the drift limit never falls below the registered timer floor', () => {
  assert.equal(gh51WarmPilotRules.trendFloorMs, 0.01);
  // Every value flat except prepare-ms at the recorded iteration (4), 0.125 + top; the tail is iterations 3 and 4.
  const small = top => e.map((_, block) => ({block, problems: [], outputs: Object.fromEntries(groups.map(group => {
    const at = i => ({'frame-ms': 8, 'prepare-ms': i === 4 ? 0.125 + top : 0.125, 'first-draw-ms': 8, 'read-ms': 1, 'parse-ms': 0.5});
    return [group, {group, warmup: 4, warmupTrace: [0, 1, 2, 3].map(at), metrics: at(4)}];
  }))}));
  // Tolerance max(0.01, 0.05 x 0.125) = 0.01; a quarter of it is 0.0025, so the limit is the floor, 0.01.
  const within = summarize(small(0.0078125));
  assert.deepEqual([within.settle.tail['pass-on']['prepare-ms'].limit, within.settle.converged, within.candidates.warmup], [0.01, true, 1]);
  const over = summarize(small(0.015625));
  assert.deepEqual([over.settle.converged, over.candidates.warmup], [false, null]);
  // A plan registered before the floor (its rules have no trendFloorMs) keeps the limit it registered.
  const {trendFloorMs: _, ...before} = rules;
  const old = summarize(small(0.0078125), {rules: before});
  assert.deepEqual([old.settle.tail['pass-on']['prepare-ms'].limit, old.settle.converged, old.candidates.warmup], [0.0025, false, null]);
});

// GH-51 AC-13: the warm-up count is a policy value (warmupPolicy, 60). The pilot reports the candidate values at that
// iteration; the tail drift and the first settled iteration are diagnostics and do not withhold the count.
test('GH-51 AC-13: a policy warm-up count gives the candidate values at that iteration whatever the tail does', () => {
  assert.equal(gh51WarmPilotRules.warmupPolicy, 60);
  const policy = {...rules, warmupPolicy: 3};
  // Values settle only at the tail start, so the search finds no count; the policy count still gives the values.
  const late = summarize(blocks({slow: 3}), {rules: policy});
  assert.deepEqual([late.candidates.warmup, late.series.settled.iteration, late.settle.gating, late.settle.firstSettled], [3, 3, false, null]);
  // A drifting tail is reported, not used as a gate.
  const drift = Array.from({length: 6}, (_, block) => ({block, problems: [], outputs: Object.fromEntries(groups.map(group => {
    const at = i => ({'frame-ms': 10 + 0.04 * i, 'prepare-ms': 3, 'first-draw-ms': 13 + 0.04 * i, 'read-ms': 1, 'parse-ms': 0.5});
    return [group, {group, warmup: 30, warmupTrace: Array.from({length: 30}, (_, i) => at(i)), metrics: at(30)}];
  }))}));
  const drifting = summarize(drift, {warmup: 30, rules: {...searchRules, warmupPolicy: 30}});
  assert.deepEqual([drifting.settle.converged, drifting.settle.gating, drifting.candidates.warmup, drifting.series.settled.iteration], [false, false, 30, 30]);
  // The first settled iteration is found even when the tail drifts: the frame stays within 0.05 x 11 of the tail p50 from 12.
  assert.equal(drifting.settle.firstSettled, 12);
  // A settled run reports the first settled iteration as a diagnostic beside the policy count.
  const settled = summarize(blocks(), {rules: policy});
  assert.deepEqual([settled.candidates.warmup, settled.settle.firstSettled, settled.settle.converged], [3, 1, true]);
  // Rules without a policy count keep the search, gated by the tail.
  const searched = summarize(blocks({slow: 3}));
  assert.deepEqual([searched.candidates.warmup, searched.settle.gating, searched.series.settled], [null, true, null]);
  assert.equal(summarize(blocks()).candidates.warmup, 1);
  // A plan whose warm-ups do not reach the policy count cannot report it.
  for (const bad of [5, 0, 2.5]) assert.throws(() => summarize(blocks(), {rules: {...rules, warmupPolicy: bad}}), /policy/i, String(bad));
});

// GH-51 AC-13: the summary code that applies the rules must be the code of the plan's source commit, in a clean checkout.
test('GH-51 AC-13: the summarizer runs only the summary code of the plan commit from a clean checkout', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-warm-summarizer-'));
  try {
    const git = (...args) => execFileSync('git', ['-c', 'user.name=test', '-c', 'user.email=test@example.invalid', '-c', 'core.autocrlf=false', ...args], {cwd: root, encoding: 'utf8'}).trim();
    git('init', '-q');
    await mkdir(join(root, 'tools'), {recursive: true});
    for (const file of warmPilot.gh51WarmPilotSummarizerFiles) await writeFile(join(root, file), `// ${file}\n`);
    await writeFile(join(root, 'README.md'), 'a\n');
    git('add', '-A');
    git('commit', '-q', '-m', 'plan source');
    const planCommit = git('rev-parse', 'HEAD');
    assert.deepEqual(warmPilot.verifyGh51WarmPilotSummarizer(root, planCommit), {commit: planCommit, planCommit});
    // A later commit that leaves the summary code alone (the plan file itself, for example) is the same summarizer.
    await writeFile(join(root, 'README.md'), 'b\n');
    git('commit', '-q', '-am', 'plan file');
    const later = git('rev-parse', 'HEAD');
    assert.deepEqual(warmPilot.verifyGh51WarmPilotSummarizer(root, planCommit), {commit: later, planCommit});
    // A change to the summary code after the plan, committed or not, is refused.
    await writeFile(join(root, 'tools/gh51-warm-pilot.mjs'), '// changed\n');
    assert.throws(() => warmPilot.verifyGh51WarmPilotSummarizer(root, planCommit), /clean/);
    git('commit', '-q', '-am', 'changed rules code');
    assert.throws(() => warmPilot.verifyGh51WarmPilotSummarizer(root, planCommit), /summary code/);
    assert.throws(() => warmPilot.verifyGh51WarmPilotSummarizer(root, 'f'.repeat(40)), /commit/);
  } finally { await rm(root, {recursive: true, force: true}); }
});

test('GH-51 AC-13: the summary refuses a plan without registered rules', () => {
  assert.throws(() => summarize(blocks(), {rules: undefined}), /rules/);
});

// GH-51 AC-11 AC-15: the summary goes to the public repository, so the text is refused if it names a private path, and the
// refusal does not repeat the path.
test('GH-51 AC-11: the warm pilot report refuses a private path without repeating it', () => {
  const privacy = {home: 'C:\\Users\\alice', user: 'alice'};
  assert.match(formatGh51WarmPilotSummary({ok: true}, privacy), /"ok": true/);
  assert.throws(() => formatGh51WarmPilotSummary({path: 'C:\\Users\\alice\\out'}, privacy), error => !/alice/.test(error.message) && /private path/.test(error.message));
});

// GH-51 AC-15: block files are read from the run's manifest with the hashes the run recorded. A block whose evidence is
// not intact carries its problems; outputs come from the process records that ended ok.
test('GH-51 AC-15: warm pilot blocks are read from the manifest', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-warm-read-'));
  try {
    const bytes = Buffer.from(JSON.stringify(plan));
    const planId = createHash('sha256').update(bytes).digest('hex');
    const sha = data => createHash('sha256').update(data).digest('hex');
    const intact = {pilot: true, freeze: {planId}, start: {planId}, runId: 'pilot-warm', processesComplete: true, isolationAfter: 'unchanged',
      fixed: {applied: true, after: {source: 'clean', inputs: 'unchanged', external: 'unchanged'}}, registration: {authenticated: true}};
    const files = [];
    const write = async (block, evidence) => {
      const raw = join(root, `block-${block}.jsonl`), processes = raw + '.processes.json';
      const rawBytes = Buffer.from(`raw ${block}\n`), evidenceBytes = Buffer.from(JSON.stringify(evidence));
      await writeFile(raw, rawBytes);
      await writeFile(processes, evidenceBytes);
      return {path: raw, sha256: sha(rawBytes), processes: {path: processes, sha256: sha(evidenceBytes)}};
    };
    for (const {block, outputs} of blocks()) {
      const records = groups.map(group => ({group, status: 'ok', stdoutBase64: Buffer.from(JSON.stringify(outputs[group])).toString('base64')}));
      // A failed process can still have printed output; it is not used.
      if (block === 2) records[1] = {...records[1], status: 'exit-failed'};
      const evidence = {...intact, blockIndex: block, processRecords: records};
      if (block === 3) evidence.registration = {authenticated: false};
      if (block === 4) delete evidence.pilot;
      files.push(await write(block, evidence));
    }
    const read = await readGh51WarmPilotBlocks({planBytes: bytes, runId: 'pilot-warm', files});
    assert.deepEqual(read.map(x => x.block), [0, 1, 2, 3, 4, 5]);
    assert.equal(read[2].outputs['pass-on'], null);
    assert.equal(read[0].outputs['pass-on'].metrics['frame-ms'], 8);
    assert.deepEqual(read.map(x => x.problems), [[], [], [], ['registration not authenticated'], ['not a pilot block'], []]);
    const tampered = {...files[0], processes: {...files[0].processes, sha256: 'c'.repeat(64)}};
    await assert.rejects(readGh51WarmPilotBlocks({planBytes: bytes, runId: 'pilot-warm', files: [tampered, ...files.slice(1)]}), /hash/i);
    const rawTampered = {...files[0], sha256: 'c'.repeat(64)};
    await assert.rejects(readGh51WarmPilotBlocks({planBytes: bytes, runId: 'pilot-warm', files: [rawTampered, ...files.slice(1)]}), /hash/i);
    await assert.rejects(readGh51WarmPilotBlocks({planBytes: bytes, runId: 'pilot-other', files}), /plan and run/);
    await assert.rejects(readGh51WarmPilotBlocks({planBytes: Buffer.from('{}'), runId: 'pilot-warm', files}), /plan and run/);
    await assert.rejects(readGh51WarmPilotBlocks({planBytes: bytes, runId: 'pilot-warm', files: [files[0], files[0]]}), /duplicate/i);
    await assert.rejects(readGh51WarmPilotBlocks({planBytes: bytes, runId: 'pilot-warm', files: []}), /files/i);

    // The CLI reads the manifest and refuses a plan whose rules are not the registered rules of this code.
    const cli = fileURLToPath(new URL('../tools/summarize-gh51-warm-pilot.mjs', import.meta.url));
    await writeFile(join(root, 'manifest.json'), JSON.stringify(files));
    await writeFile(join(root, 'plan.json'), bytes);
    const refused = spawnSync(process.execPath, [cli, join(root, 'plan.json'), 'pilot-warm', join(root, 'manifest.json')], {encoding: 'utf8'});
    assert.notEqual(refused.status, 0);
    assert.match(refused.stderr, /rules/);
    // With the registered rules it still refuses a plan that names no source commit: the summary code must be the plan's.
    await writeFile(join(root, 'plan.json'), JSON.stringify({...plan, rules: gh51WarmPilotRules}));
    const noCommit = spawnSync(process.execPath, [cli, join(root, 'plan.json'), 'pilot-warm', join(root, 'manifest.json')], {encoding: 'utf8'});
    assert.notEqual(noCommit.status, 0);
    assert.match(noCommit.stderr, /commit/);
  } finally { await rm(root, {recursive: true, force: true}); }
});

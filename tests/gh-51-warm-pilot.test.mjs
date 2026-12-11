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
import {gh51WarmPilotRules, readGh51WarmPilotBlocks, summarizeGh51WarmPilot} from '../tools/gh51-warm-pilot.mjs';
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
  const plan = JSON.parse(buildGh51PilotPlan({...planOptions, cache: 'warm', warmup: 30, attempts: 30}).toString('utf8'));
  assert.deepEqual([plan.kind, plan.cache, plan.warmup, plan.summary.attempts], ['pilot', 'warm', 30, 30]);
  for (const group of groups) {
    assert.deepEqual(plan.commands[group].args, ['runtimes/threejs/gh51-browser-runner.mjs', planOptions.browser, planOptions.playwright, '-', group, 'wrappers', '30']);
  }
  // The cold plan keeps its form: no warm-up field and five arguments.
  const cold = JSON.parse(buildGh51PilotPlan(planOptions).toString('utf8'));
  assert.deepEqual([cold.cache, Object.hasOwn(cold, 'warmup'), cold.commands['pass-on'].args.length], ['cold', false, 5]);
  for (const options of [{cache: 'warm'}, {cache: 'warm', warmup: 0}, {cache: 'warm', warmup: 1001}, {cache: 'warm', warmup: 2.5}, {cache: 'cold', warmup: 3}, {cache: 'hot'}]) {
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
  } finally { await rm(root, {recursive: true, force: true}); }
});

// Six blocks, warm-up count 4 (iterations 0-3 are the warm-up trace, 4 is the recorded measurement). Every group's first
// iteration is 5 ms slower (frame) and 2 ms slower (prepare); `late` keeps pass-on 1 ms slower at iteration 1 as well.
const e = [0, 0.1, -0.1, 0.2, -0.2, 0];
const f = [0, 0.1, 0, -0.1, 0, 0];
const base = {'pass-off': {frame: 10, prepare: 3}, 'pass-on': {frame: 8, prepare: 3.2}, 'manual-optimized': {frame: 6, prepare: 1}};
function output(group, iteration, block, late) {
  const frame = base[group].frame + (iteration === 0 ? 5 : 0) + (late && group === 'pass-on' && iteration === 1 ? 1 : 0) + e[block] + (group === 'pass-on' ? f[block] : 0);
  const prepare = base[group].prepare + (iteration === 0 ? 2 : 0);
  return {'frame-ms': frame, 'prepare-ms': prepare, 'first-draw-ms': prepare + frame,
    ...(group === 'manual-optimized' ? {} : {'read-ms': 1, 'parse-ms': 0.5})};
}
const blocks = (late = false) => e.map((_, block) => ({block, outputs: Object.fromEntries(groups.map(group => [group, {group, warmup: 4,
  warmupTrace: [0, 1, 2, 3].map(i => output(group, i, block, late)), metrics: output(group, 4, block, late)}]))}));
const plan = {groups, warmup: 4, summary: {attempts: 6, comparisons: [{baseline: 'pass-off', candidate: 'pass-on'}, {baseline: 'pass-off', candidate: 'manual-optimized'}]}};

// GH-51 AC-13 AC-15: the candidate values come from the pilot by rules fixed before it runs (gh51WarmPilotRules): the
// warm-up count where every group's p50 settles, a noise boundary from the spread of paired differences, a minimum gain
// and regression limits as the larger of the noise boundary and a share of the baseline, and the attempt limit from the
// pilot's unusable blocks.
test('GH-51 AC-15: the warm pilot summary derives the candidate values by the registered rules', () => {
  const rules = {...gh51WarmPilotRules, tailIterations: 2};
  const summary = summarizeGh51WarmPilot({plan, blocks: blocks(), rules});
  assert.deepEqual([summary.blocks, summary.usableBlocks, summary.invalidRate], [6, 6, 0]);
  assert.deepEqual(summary.iterations['pass-off']['frame-ms'].map(x => x.p50), [15, 10, 10, 10, 10]);
  assert.deepEqual(summary.iterations['pass-off']['frame-ms'].map(x => x.n), [6, 6, 6, 6, 6]);
  assert.equal(summary.candidates.warmup, 1);
  assert.equal(summarizeGh51WarmPilot({plan, blocks: blocks(true), rules}).candidates.warmup, 2);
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
  // A block without every group's output is not used and counts toward the unusable rate.
  const partial = blocks();
  partial[5].outputs['manual-optimized'] = null;
  const partialSummary = summarizeGh51WarmPilot({plan, blocks: partial, rules});
  assert.deepEqual([partialSummary.usableBlocks, partialSummary.invalidRate], [5, 1 / 6]);
  assert.equal(partialSummary.series.warm.comparisons[0].primary.n, 5);
  // Half the blocks unusable: no attempt limit is proposed.
  const broken = blocks();
  for (const k of [0, 1, 2]) broken[k].outputs['pass-on'] = null;
  assert.equal(summarizeGh51WarmPilot({plan, blocks: broken, rules}).candidates.maxAttempts, null);
  // A trace of another length is refused.
  const short = blocks();
  short[0].outputs['pass-on'].warmupTrace.pop();
  assert.throws(() => summarizeGh51WarmPilot({plan, blocks: short, rules}), /trace/);
  // The noise boundary grows with the spread of the paired differences.
  const spread = blocks();
  spread[3].outputs['pass-on'].metrics['frame-ms'] += 2;
  spread[4].outputs['pass-on'].metrics['frame-ms'] -= 2;
  spread[1].outputs['pass-on'].metrics['frame-ms'] += 2;
  spread[5].outputs['pass-on'].metrics['frame-ms'] -= 2;
  // One block whose first draw regresses far more moves p95 by more than its limit: that guard is judged by p50.
  const outlier = blocks();
  outlier[0].outputs['pass-on'].metrics['first-draw-ms'] += 100;
  const outlierGuard = summarizeGh51WarmPilot({plan, blocks: outlier, rules}).series.warm.comparisons[0].guards.find(x => x.metric === 'first-draw-ms');
  assert.deepEqual([outlierGuard.statistic, outlierGuard.recommendedStatistic], ['p95', 'p50']);
  // The tail never includes iteration 0, even when tailIterations reaches back to it: with one warm-up and a first
  // measurement far below the rest, the recorded iteration alone is the tail.
  const single = blocks().map(({block, outputs}) => ({block, outputs: Object.fromEntries(groups.map(group => [group,
    {...outputs[group], warmupTrace: [{'frame-ms': 1, 'prepare-ms': 1, 'first-draw-ms': 2}]}]))}));
  assert.equal(summarizeGh51WarmPilot({plan: {...plan, warmup: 1}, blocks: single, rules: gh51WarmPilotRules}).candidates.warmup, 1);
  // Gains [2, -0.1, 2, 0.1, 4, 4]: median 2, median absolute deviation 1.9, so 2 x 1.2533 x 1.4826 x 1.9 / sqrt(30) = 1.289,
  // rounded up to 1.29.
  assert.equal(summarizeGh51WarmPilot({plan, blocks: spread, rules}).series.warm.comparisons[0].primary.noise, 1.29);
});

// GH-51 AC-15: block files are read with their registration and process evidence; outputs come from the process records.
test('GH-51 AC-15: warm pilot blocks are read from the run directory', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-warm-read-'));
  try {
    const bytes = Buffer.from(JSON.stringify(plan));
    const planId = createHash('sha256').update(bytes).digest('hex');
    for (const {block, outputs} of blocks()) {
      const records = groups.map(group => ({group, status: 'ok', stdoutBase64: Buffer.from(JSON.stringify(outputs[group])).toString('base64')}));
      if (block === 2) records[1] = {group: 'pass-on', status: 'exit-failed'};
      await writeFile(join(root, `block-${block}.jsonl.processes.json`), JSON.stringify({pilot: true, start: {planId}, runId: 'pilot-warm', blockIndex: block, processRecords: records}));
    }
    const read = await readGh51WarmPilotBlocks(bytes, root);
    assert.deepEqual(read.map(x => x.block), [0, 1, 2, 3, 4, 5]);
    assert.equal(read[2].outputs['pass-on'], null);
    assert.equal(read[0].outputs['pass-on'].metrics['frame-ms'], 8);
    await writeFile(join(root, 'block-6.jsonl.processes.json'), JSON.stringify({pilot: true, start: {planId: 'b'.repeat(64)}, runId: 'pilot-warm', blockIndex: 6, processRecords: []}));
    await assert.rejects(readGh51WarmPilotBlocks(bytes, root), /plan/);
    await rm(join(root, 'block-6.jsonl.processes.json'));
    await writeFile(join(root, 'block-6.jsonl.processes.json'), JSON.stringify({pilot: true, start: {planId}, runId: 'pilot-other', blockIndex: 6, processRecords: []}));
    await assert.rejects(readGh51WarmPilotBlocks(bytes, root), /run/);
    await rm(join(root, 'block-6.jsonl.processes.json'));
    await writeFile(join(root, 'block-7.jsonl.processes.json'), JSON.stringify({pilot: true, start: {planId}, runId: 'pilot-warm', blockIndex: 6, processRecords: []}));
    await assert.rejects(readGh51WarmPilotBlocks(bytes, root), /block/);
    await rm(join(root, 'block-7.jsonl.processes.json'));
    // The CLI prints the summary.
    await writeFile(join(root, 'plan.json'), bytes);
    const cli = fileURLToPath(new URL('../tools/summarize-gh51-warm-pilot.mjs', import.meta.url));
    const printed = JSON.parse(execFileSync(process.execPath, [cli, join(root, 'plan.json'), root], {encoding: 'utf8'}));
    assert.deepEqual([printed.blocks, printed.usableBlocks], [6, 5]);
  } finally { await rm(root, {recursive: true, force: true}); }
});

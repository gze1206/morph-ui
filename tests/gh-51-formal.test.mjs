import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {mkdtemp, readdir, readFile, rm, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {fileURLToPath} from 'node:url';
import {spawnSync} from 'node:child_process';
import {gh51FormalValidityRule, runGh51FormalRun, verifyGh51FormalPlan} from '../tools/gh51-formal.mjs';
import {gh51PairedSummary, readGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {buildGh51JobRunner} from '../tools/gh51-job-build.mjs';

const windows = process.platform === 'win32';
if (windows) {
  test.before(() => { buildGh51JobRunner(); });
}
const groups = ['pass-off', 'pass-on', 'manual-optimized'];
const runner = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
const comparison = candidate => ({kind: 'pass', baseline: 'pass-off', candidate,
  primary: {metric: 'frame-ms', unit: 'ms', direction: 'lower-is-better', denominator: 'none', thresholdUnit: 'ms', workload: 'wrappers',
    noise: {value: 0.5, unit: 'ms', method: 'test value'}, minimumGain: 1, maxRegression: 1},
  guardrails: [{metric: 'prepare-ms', unit: 'ms', direction: 'lower-is-better', denominator: 'none', thresholdUnit: 'ms',
    noise: {value: 0.5, unit: 'ms', method: 'test value'}, maxRegression: 1, statistic: 'p50'}]});

function formalPlan(fake, overrides = {}) {
  return {kind: 'formal', target: {engine: 'threejs', workload: 'wrappers', stage: 'display'}, groups,
    commands: Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: [runner, 'unused', fake, '-', group]}])),
    metrics: [{name: 'frame-ms', unit: 'ms', direction: 'lower-is-better'}, {name: 'prepare-ms', unit: 'ms', direction: 'lower-is-better'}],
    timeoutMs: 10000,
    series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 4}, {cache: 'warm', warmup: 2, validTarget: 1, maxAttempts: 2}],
    validity: gh51FormalValidityRule,
    runs: {count: 2, minIntervalMinutes: 30},
    comparisons: [comparison('pass-on'), comparison('manual-optimized')],
    ...overrides};
}

// The fake browser counts collector processes in a shared file so a test can fail a chosen process. Each call of evaluate
// is logged with the group, so warm-ups are visible.
async function writeFake(root, control) {
  const fake = join(root, 'fake-playwright.mjs');
  const counter = join(root, 'counter.txt');
  const calls = join(root, 'calls.txt');
  await writeFile(join(root, 'control.json'), JSON.stringify(control));
  await writeFile(fake, `import {appendFileSync, existsSync, readFileSync, writeFileSync} from 'node:fs';
    const control = JSON.parse(readFileSync(${JSON.stringify(join(root, 'control.json'))}, 'utf8'));
    const process_ = existsSync(${JSON.stringify(counter)}) ? Number(readFileSync(${JSON.stringify(counter)}, 'utf8')) : 0;
    writeFileSync(${JSON.stringify(counter)}, String(process_ + 1));
    export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
      newPage: async () => ({goto: async () => {}, evaluate: async (_, group) => {
        appendFileSync(${JSON.stringify(calls)}, process_ + ' ' + group + '\\n');
        if ((control.fail ?? []).includes(process_)) throw new Error('simulated failure');
        return {engine: 'threejs', workload: 'wrappers', stage: 'display', group, replayPass: true, hasPixels: true,
          frameSha256: (control.otherFrame ?? []).includes(process_) ? 'b'.repeat(64) : 'a'.repeat(64),
          metrics: {'frame-ms': 2 + process_, 'prepare-ms': 1}};
      }})})};`);
  return {fake, calls};
}

function registration(plan) {
  const bytes = Buffer.from(JSON.stringify(plan));
  const planId = createHash('sha256').update(bytes).digest('hex');
  const freeze = {planId, commit: 'a'.repeat(40), planUrl: `https://github.com/gze1206/morph-ui/blob/${'a'.repeat(40)}/docs/benchmarks/gh-51/formal.json`,
    recordUrl: 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456', timestamp: '2026-01-01T00:00:00Z'};
  return {bytes, planId, freeze};
}

// GH-51 AC-13 AC-15: the registered plan fixes the series, warm-ups, valid target, attempt limit, validity rule and
// independent runs, and the thresholds the decision uses.
test('GH-51 AC-13: a formal plan must register series, warm-ups, targets, the validity rule, runs and thresholds', () => {
  const plan = formalPlan('C:\\fake.mjs');
  assert.doesNotThrow(() => verifyGh51FormalPlan(plan));
  const bad = [
    {kind: 'pilot'},
    {series: []},
    {series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 4}, {cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 4}]},
    {series: [{cache: 'cold', warmup: 1, validTarget: 2, maxAttempts: 4}]},
    {series: [{cache: 'warm', warmup: 0, validTarget: 2, maxAttempts: 4}]},
    {series: [{cache: 'cold', warmup: 0, validTarget: 5, maxAttempts: 4}]},
    {series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 4, extra: true}]},
    {validity: 'other-rule'},
    {runs: {count: 1, minIntervalMinutes: 30}},
    {runs: {count: 2}},
    {metrics: [{name: 'frame-ms', unit: 'ms'}]},
    {comparisons: []},
    {comparisons: [{...comparison('pass-on'), primary: {...comparison('pass-on').primary, noise: undefined}}]},
    {comparisons: [comparison('other-group')]},
    {comparisons: [{...comparison('pass-on'), primary: {...comparison('pass-on').primary, metric: 'unknown-ms'}}]},
  ];
  for (const override of bad) assert.throws(() => verifyGh51FormalPlan({...plan, ...override}), undefined, JSON.stringify(override));
});

// GH-51 AC-13 AC-15 AC-16: attempts follow the six permutations, validity is decided by the registered mechanical rule
// without the metric values, a series stops when the valid target is reached, and warm runs repeat the measurement in the
// same page before the recorded one.
test('GH-51 AC-15: the formal run stops each series at its valid target and keeps cold and warm series apart', {timeout: 180000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-'));
  try {
    // Process 4 is cold attempt 1, position 1 (manual-optimized in that order): the attempt is invalid, so the cold series
    // needs attempts 0, 1 and 2.
    const {fake, calls} = await writeFake(root, {fail: [4]});
    const plan = formalPlan(fake);
    const {bytes, planId, freeze} = registration(plan);
    const output = join(root, 'run');
    const result = await runGh51FormalRun({planBytes: bytes, freeze, runId: 'formal-1', cwd: root, outputDir: output});
    assert.deepEqual(result.series.map(x => [x.cache, x.status, x.attempts, x.valid]), [['cold', 'complete', 3, 2], ['warm', 'complete', 1, 1]]);
    const files = (await readdir(output)).sort();
    assert.deepEqual(files, ['cold-0.jsonl', 'cold-0.jsonl.processes.json', 'cold-0.started.json', 'cold-1.jsonl', 'cold-1.jsonl.processes.json',
      'cold-1.started.json', 'cold-2.jsonl', 'cold-2.jsonl.processes.json', 'cold-2.started.json', 'run.json',
      'warm-0.jsonl', 'warm-0.jsonl.processes.json', 'warm-0.started.json']);
    const run = JSON.parse(await readFile(join(output, 'run.json'), 'utf8'));
    assert.equal(run.start.planId, planId);
    assert.equal(run.runId, 'formal-1');
    const evidence = async name => JSON.parse(await readFile(join(output, `${name}.jsonl.processes.json`), 'utf8'));
    assert.deepEqual(await Promise.all(['cold-0', 'cold-1', 'cold-2', 'warm-0'].map(async name => (await evidence(name)).blockValid)), [true, false, true, true]);
    assert.match((await evidence('cold-1')).invalidReasons.join(';'), /manual-optimized.*process/i);
    // Raw samples: valid attempts are ok; the other groups of the invalid attempt keep their values as excluded.
    const raw = async name => readGh51RawSamples(join(output, `${name}.jsonl`), {sha256: createHash('sha256').update(await readFile(join(output, `${name}.jsonl`))).digest('hex'), planId, runId: 'formal-1'});
    const cold1 = (await raw('cold-1')).samples;
    assert.deepEqual(cold1.filter(x => x.group === 'manual-optimized').map(x => x.status), ['failed', 'failed']);
    // The group before the failure keeps its values as excluded. The group after it is excluded too where the job helper
    // confirmed the failed group's cleanup; the process-group path (POSIX) may not start it and records it as failed.
    assert.ok(cold1.filter(x => x.group === 'pass-off').every(x => x.status === 'excluded' && Number.isFinite(x.value) && /attempt invalid/.test(x.reason)));
    assert.ok(cold1.filter(x => x.group === 'pass-on').every(x => (x.status === 'excluded' && Number.isFinite(x.value) && /attempt invalid/.test(x.reason)) ||
      (x.status === 'failed' && x.value === null && /process/.test(x.reason))));
    if (windows) assert.ok(cold1.filter(x => x.group === 'pass-on').every(x => x.status === 'excluded'));
    const warm0 = (await raw('warm-0')).samples;
    assert.ok(warm0.every(x => x.cache === 'warm' && x.status === 'ok'));
    assert.ok((await raw('cold-0')).samples.every(x => x.cache === 'cold' && x.status === 'ok'));
    // Block order follows the permutation of the attempt number within each series.
    assert.deepEqual((await raw('cold-1')).samples[0].order, ['pass-off', 'manual-optimized', 'pass-on']);
    assert.deepEqual(warm0[0].order, ['pass-off', 'pass-on', 'manual-optimized']);
    // Cold collectors measure once; warm collectors run two warm-ups and then the recorded measurement.
    const perProcess = new Map();
    for (const line of (await readFile(calls, 'utf8')).trimEnd().split('\n')) {
      const [process_] = line.split(' ');
      perProcess.set(process_, (perProcess.get(process_) ?? 0) + 1);
    }
    // Nine cold processes (eight where the process-group path did not start the group after the failure), then three warm.
    const counts = [...perProcess.values()];
    assert.deepEqual(counts.slice(-3), [3, 3, 3]);
    assert.ok(counts.slice(0, -3).every(count => count === 1) && counts.length === (windows ? 12 : counts.length) && [11, 12].includes(counts.length), JSON.stringify(counts));
    // The paired summary accepts the samples of one series as they are.
    const cold = [];
    for (const name of ['cold-0', 'cold-1', 'cold-2']) cold.push(...(await raw(name)).samples.filter(x => x.metric === 'frame-ms'));
    const summary = gh51PairedSummary({planId, runId: 'formal-1'}, {groups, baseline: 'pass-off', candidate: 'pass-on', direction: 'lower-is-better', attempts: 3,
      scope: {engine: 'threejs', workload: 'wrappers', stage: 'display', cache: 'cold', metric: 'frame-ms', unit: 'ms'}}, cold);
    assert.deepEqual(summary.excludedBlocks, [1]);
    assert.equal(summary.groups['pass-off'].n, 2);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-13: a series that cannot reach its target stops at the attempt limit and is deferred; a frame that differs
// between groups makes the attempt invalid.
test('GH-51 AC-13: a series is deferred at its attempt limit and a frame mismatch invalidates the attempt', {timeout: 120000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-defer-'));
  try {
    const {fake} = await writeFake(root, {otherFrame: [0, 4]});
    const plan = formalPlan(fake, {series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 2}]});
    const {bytes, freeze} = registration(plan);
    const output = join(root, 'run');
    const result = await runGh51FormalRun({planBytes: bytes, freeze, runId: 'formal-1', cwd: root, outputDir: output});
    assert.deepEqual(result.series.map(x => [x.cache, x.status, x.attempts, x.valid]), [['cold', 'defer', 2, 0]]);
    const evidence = JSON.parse(await readFile(join(output, 'cold-0.jsonl.processes.json'), 'utf8'));
    assert.equal(evidence.blockValid, false);
    assert.match(evidence.invalidReasons.join(';'), /frame/i);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-13: a run can stop after a number of attempts and resume; an attempt that started but left no result counts as
// an invalid attempt and is never repeated.
test('GH-51 AC-13: a formal run resumes after a stop and records an interrupted attempt without repeating it', {timeout: 180000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-resume-'));
  try {
    const {fake} = await writeFake(root, {});
    const plan = formalPlan(fake, {series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 4}]});
    const {bytes, freeze} = registration(plan);
    const output = join(root, 'run');
    const options = {planBytes: bytes, freeze, runId: 'formal-1', cwd: root, outputDir: output};
    const first = await runGh51FormalRun({...options, attemptLimit: 1});
    assert.deepEqual(first.series.map(x => [x.status, x.attempts, x.valid]), [['continue', 1, 1]]);
    const start = JSON.parse(await readFile(join(output, 'run.json'), 'utf8')).start;
    // A stop between the start marker and the result: the next invocation records it as interrupted.
    await writeFile(join(output, 'cold-1.started.json'), JSON.stringify({attempt: 1}) + '\n');
    const second = await runGh51FormalRun(options);
    assert.deepEqual(second.series.map(x => [x.status, x.attempts, x.valid]), [['complete', 3, 2]]);
    assert.deepEqual(JSON.parse(await readFile(join(output, 'run.json'), 'utf8')).start, start);
    const interrupted = JSON.parse(await readFile(join(output, 'cold-1.jsonl.processes.json'), 'utf8'));
    assert.equal(interrupted.blockValid, false);
    assert.equal(interrupted.interrupted, true);
    const samples = (await readFile(join(output, 'cold-1.jsonl'), 'utf8')).trimEnd().split('\n').slice(1).map(JSON.parse);
    assert.ok(samples.length > 0 && samples.every(x => x.status === 'failed' && /interrupted/.test(x.reason)));
    // A completed run does nothing more; a different plan cannot continue it.
    assert.deepEqual((await runGh51FormalRun(options)).series.map(x => [x.status, x.attempts]), [['complete', 3]]);
    const other = registration({...plan, timeoutMs: 9000});
    await assert.rejects(runGh51FormalRun({...options, planBytes: other.bytes, freeze: other.freeze}), /plan/i);
    await assert.rejects(runGh51FormalRun({...options, runId: 'formal-2'}), /run/i);
  } finally { await rm(root, {recursive: true, force: true}); }
});

test('GH-51 AC-12: a formal run without a fixed section is refused when fixed is required', async () => {
  const plan = formalPlan('C:\\fake.mjs');
  const {bytes, freeze} = registration(plan);
  await assert.rejects(runGh51FormalRun({planBytes: bytes, freeze, runId: 'formal-1', cwd: tmpdir(), outputDir: join(tmpdir(), 'gh51-unused'), requireFixed: true}), /fixed/i);
  // The CLI always requires the fixed section, checks the public paths and refuses node options.
  const cli = spawnSync(process.execPath, ['--no-warnings', fileURLToPath(new URL('../tools/run-gh51-formal.mjs', import.meta.url))], {encoding: 'utf8'});
  assert.notEqual(cli.status, 0);
  assert.match(cli.stderr, /node options/i);
});

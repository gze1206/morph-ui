import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {mkdtemp, readdir, readFile, rm, writeFile} from 'node:fs/promises';
import {existsSync} from 'node:fs';
import {homedir, tmpdir} from 'node:os';
import {join} from 'node:path';
import {fileURLToPath} from 'node:url';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt, gh51FormalValidityRule, runGh51FormalRun, verifyGh51FormalPlan} from '../tools/gh51-formal.mjs';
import {passingWrapperRecord} from './gh-51-wrapper-record.mjs';
import {gh51BlockOrder, gh51PairedSummary, readGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {buildGh51JobRunner} from '../tools/gh51-job-build.mjs';

const windows = process.platform === 'win32';
if (windows) {
  test.before(() => { buildGh51JobRunner(); });
}
const groups = ['pass-off', 'pass-on', 'manual-optimized'];
const runner = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
// GH-51 AC-3 AC-11: every comparison states its side cost: a cap on a MorphUI candidate's input read and parse, or not
// applicable for the manual group, which reads no input.
const sideCost = {metric: 'read-parse-ms', unit: 'ms', group: 'pass-on', statistic: 'p50', cap: 16.7, cache: 'cold', method: 'one 60 Hz frame; policy value, not set from data'};
const noInput = {status: 'not-applicable', reason: 'the manual group reads no input'};
const comparison = candidate => ({kind: 'pass', baseline: 'pass-off', candidate,
  sideCost: candidate === 'manual-optimized' ? noInput : {...sideCost, group: candidate},
  primary: {metric: 'frame-ms', unit: 'ms', direction: 'lower-is-better', denominator: 'none', thresholdUnit: 'ms', workload: 'wrappers',
    noise: {value: 0.5, unit: 'ms', method: 'test value'}, minimumGain: 1, maxRegression: 1},
  guardrails: [{metric: 'prepare-ms', unit: 'ms', direction: 'lower-is-better', denominator: 'none', thresholdUnit: 'ms',
    noise: {value: 0.5, unit: 'ms', method: 'test value'}, maxRegression: 1, statistic: 'p50'}]});

function formalPlan(fake, overrides = {}) {
  const series = overrides.series ?? [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 4}, {cache: 'warm', warmup: 2, validTarget: 1, maxAttempts: 2}];
  return {kind: 'formal', target: {engine: 'threejs', workload: 'wrappers', stage: 'display'}, groups,
    commands: Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: [runner, 'unused', fake, '-', group]}])),
    metrics: [{name: 'frame-ms', unit: 'ms', direction: 'lower-is-better'}, {name: 'prepare-ms', unit: 'ms', direction: 'lower-is-better'}],
    timeoutMs: 10000,
    series,
    validity: gh51FormalValidityRule,
    runs: {count: 2, minIntervalMinutes: 30, ids: ['formal-1', 'formal-2']},
    comparisons: [comparison('pass-on'), comparison('manual-optimized')],
    rationale: {pilot: [{ref: 'docs/benchmarks/gh-51/pilot-2026-12-11.json', sha256: 'd'.repeat(64)}], warmup: 'test warm-up rationale',
      p95: 'test p95 sample size rationale'},
    decision: {target: {tfm: 'browser-esm', hostRuntime: 'Edge'}, affectedTargets: [{tfm: 'browser-esm', hostRuntime: 'Edge'}],
      series: Array.isArray(series) && series.length ? [...new Set(series.map(x => x?.cache))] : ['cold']},
    conformance: {status: 'unverified', evidence: []},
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
      newPage: async () => ({goto: async () => {}, focus: async () => {}, keyboard: {press: async () => {}}, evaluate: async (_, group) => {
        if (typeof group === 'string' && group.startsWith('focus:')) return {'focus:active': null, 'focus:attached': false}[group] ?? null;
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

// A block runner that starts no process: each attempt's records come from `control(attempt, group)`, which returns
// changes to a record that ended `ok` with a valid collector output. `data` changes the collector output.
const fixedSection = {source: {commit: 'c'.repeat(40)}, inputs: [], external: [], environment: {browser: {status: 'observed', value: 'fake'}}};
function fakeBlock(control = () => ({}), calls = []) {
  return async (blockGroups, attempt, commands, options) => {
    calls.push({attempt, commands, options});
    return gh51BlockOrder(blockGroups, attempt).map(group => {
      const {data: dataChange = {}, ...recordChange} = control(attempt, group) ?? {};
      const data = {browser: 'fake', engine: 'threejs', workload: 'wrappers', stage: 'display', group, replayPass: true, hasPixels: true,
        frameSha256: 'a'.repeat(64), metrics: {'frame-ms': 2, 'prepare-ms': 1}, warmup: Number(commands[group].args.at(-1)),
        sourceCommit: 'c'.repeat(40), sourceClean: true, measurementReady: false, unverified: ['focus'], ...dataChange};
      return {group, status: 'ok', exitCode: 0, stdoutBase64: Buffer.from(JSON.stringify(data)).toString('base64'), stderrBase64: '',
        treeCleanup: 'confirmed', ...recordChange};
    });
  };
}
const jobIsolation = async () => ({method: 'windows-job', runnerSha256: 'e'.repeat(64)});
let clock = 0;
const now = () => new Date(Date.parse('2026-01-02T00:00:00.000Z') + 1000 * clock++).toISOString();
async function fakeRun(root, {plan: planOverrides = {}, control, isolationProbe = jobIsolation, fixedProbe, calls, outputDir, ...options} = {}) {
  const plan = formalPlan(join(root, 'unused.mjs'), {series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 3}], ...planOverrides});
  const {bytes, planId, freeze} = registration(plan);
  const output = outputDir ?? join(root, 'run');
  const result = await runGh51FormalRun({planBytes: bytes, freeze, runId: 'formal-1', cwd: root, outputDir: output, isolationProbe,
    blockRunner: fakeBlock(control, calls), fixedProbe, now, ...options});
  const evidence = async name => JSON.parse(await readFile(join(output, `${name}.jsonl.processes.json`), 'utf8'));
  const samples = async name => {
    const path = join(output, `${name}.jsonl`);
    return (await readGh51RawSamples(path, {sha256: createHash('sha256').update(await readFile(path)).digest('hex'), planId, runId: 'formal-1'})).samples;
  };
  return {result, output, evidence, samples, plan, bytes, freeze};
}
const statuses = result => result.series.map(x => [x.cache, x.status, x.attempts, x.valid]);

// GH-51 AC-13 AC-15: the registered plan fixes the series, warm-ups, valid target, attempt limit, validity rule and
// independent runs, the thresholds the decision uses, and the rationale for the warm-ups and the p95 sample size.
test('GH-51 AC-13: a formal plan must register series, warm-ups, targets, the validity rule, runs, thresholds and their rationale', () => {
  const plan = formalPlan('C:\\fake.mjs');
  assert.doesNotThrow(() => verifyGh51FormalPlan(plan));
  const otherArgs = group => ({file: process.execPath, args: [runner, group === 'pass-on' ? 'other' : 'unused', 'C:\\fake.mjs', '-', group]});
  const bad = [
    [{kind: 'pilot'}, /plan kind/],
    [{target: {engine: 'threejs', workload: 'wrappers', stage: 'other'}}, /formal target/],
    [{commands: Object.fromEntries(groups.map(group => [group, otherArgs(group)]))}, /collector command/],
    [{timeoutMs: 0}, /formal timeout/],
    [{timeoutMs: 120001}, /formal timeout/],
    [{series: []}, /formal series/],
    [{series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 4}, {cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 4}]}, /formal series/],
    [{series: [{cache: 'cold', warmup: 1, validTarget: 2, maxAttempts: 4}]}, /formal series/],
    [{series: [{cache: 'warm', warmup: 0, validTarget: 2, maxAttempts: 4}]}, /formal series/],
    [{series: [{cache: 'warm', warmup: 1001, validTarget: 2, maxAttempts: 4}]}, /formal series/],
    [{series: [{cache: 'cold', warmup: 0, validTarget: 5, maxAttempts: 4}]}, /formal series/],
    [{series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 10001}]}, /formal series/],
    [{series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 4, extra: true}]}, /formal series/],
    [{validity: 'other-rule'}, /validity rule/],
    [{runs: {count: 1, minIntervalMinutes: 30}}, /formal runs/],
    [{runs: {count: 2}}, /formal runs/],
    [{metrics: [{name: 'frame-ms', unit: 'ms'}]}, /formal metrics/],
    [{comparisons: []}, /formal comparisons/],
    [{comparisons: [{...comparison('pass-on'), primary: {...comparison('pass-on').primary, noise: undefined}}]}, /noise/],
    [{comparisons: [comparison('other-group')]}, /comparison groups/],
    [{comparisons: [{...comparison('pass-on'), primary: {...comparison('pass-on').primary, metric: 'unknown-ms'}}]}, /not registered/],
    [{rationale: undefined}, /formal rationale/],
    [{rationale: {pilot: [], warmup: 'x', p95: 'x'}}, /formal rationale/],
    [{rationale: {pilot: [{ref: 'docs/benchmarks/gh-51/p.json', sha256: 'x'}], warmup: 'x', p95: 'x'}}, /formal rationale/],
    [{rationale: {pilot: [{ref: 'docs/benchmarks/gh-51/p.json', sha256: 'd'.repeat(64)}], warmup: ' ', p95: 'x'}}, /formal rationale/],
  ];
  for (const [override, message] of bad) assert.throws(() => verifyGh51FormalPlan({...plan, ...override}), message, JSON.stringify(override));
});

// GH-51 AC-13 AC-15 AC-16: attempts follow the six permutations, validity is decided by the registered mechanical rule
// without the metric values, a series stops when the valid target is reached, and warm runs repeat the measurement in the
// same page before the recorded one.
test('GH-51 AC-15: the formal run stops each series at its valid target and keeps cold and warm series apart', {timeout: 180000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-'));
  try {
    // Process 4 is cold attempt 1, position 1: its frame differs, so the attempt is invalid and the cold series needs
    // attempts 0, 1 and 2.
    const {fake, calls} = await writeFake(root, {otherFrame: [4]});
    const plan = formalPlan(fake);
    const {bytes, planId, freeze} = registration(plan);
    const output = join(root, 'run');
    const result = await runGh51FormalRun({planBytes: bytes, freeze, runId: 'formal-1', cwd: root, outputDir: output});
    assert.deepEqual(statuses(result), [['cold', 'complete', 3, 2], ['warm', 'complete', 1, 1]]);
    assert.equal(result.stopped, null);
    const files = (await readdir(output)).sort();
    assert.deepEqual(files, ['cold-0.jsonl', 'cold-0.jsonl.processes.json', 'cold-0.started.json', 'cold-1.jsonl', 'cold-1.jsonl.processes.json',
      'cold-1.started.json', 'cold-2.jsonl', 'cold-2.jsonl.processes.json', 'cold-2.started.json', 'run.json',
      'warm-0.jsonl', 'warm-0.jsonl.processes.json', 'warm-0.started.json']);
    const run = JSON.parse(await readFile(join(output, 'run.json'), 'utf8'));
    assert.equal(run.start.planId, planId);
    assert.equal(run.runId, 'formal-1');
    const evidence = async name => JSON.parse(await readFile(join(output, `${name}.jsonl.processes.json`), 'utf8'));
    assert.deepEqual(await Promise.all(['cold-0', 'cold-1', 'cold-2', 'warm-0'].map(async name => (await evidence(name)).blockValid)), [true, false, true, true]);
    assert.match((await evidence('cold-1')).invalidReasons.join(';'), /frame/i);
    const raw = async name => readGh51RawSamples(join(output, `${name}.jsonl`), {sha256: createHash('sha256').update(await readFile(join(output, `${name}.jsonl`))).digest('hex'), planId, runId: 'formal-1'});
    assert.ok((await raw('cold-1')).samples.every(x => x.status === 'excluded' && Number.isFinite(x.value) && /attempt invalid/.test(x.reason)));
    const warm0 = (await raw('warm-0')).samples;
    assert.ok(warm0.every(x => x.cache === 'warm' && x.status === 'ok'));
    assert.ok((await raw('cold-0')).samples.every(x => x.cache === 'cold' && x.status === 'ok'));
    // Block order follows the permutation of the attempt number within each series.
    assert.deepEqual((await raw('cold-1')).samples[0].order, ['pass-off', 'manual-optimized', 'pass-on']);
    assert.deepEqual(warm0[0].order, ['pass-off', 'pass-on', 'manual-optimized']);
    // The start marker records the order and the warm-up before the attempt runs.
    assert.deepEqual(JSON.parse(await readFile(join(output, 'warm-0.started.json'), 'utf8')).order, ['pass-off', 'pass-on', 'manual-optimized']);
    assert.equal(JSON.parse(await readFile(join(output, 'warm-0.started.json'), 'utf8')).warmup, 2);
    // Cold collectors measure once; warm collectors run two warm-ups and then the recorded measurement.
    const perProcess = new Map();
    for (const line of (await readFile(calls, 'utf8')).trimEnd().split('\n')) {
      const [process_] = line.split(' ');
      perProcess.set(process_, (perProcess.get(process_) ?? 0) + 1);
    }
    assert.deepEqual([...perProcess.values()], [1, 1, 1, 1, 1, 1, 1, 1, 1, 3, 3, 3]);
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
    // This test is not about the group time limit. 60 seconds keeps a loaded host from turning the frame mismatch into a
    // timeout (the cause of one failure seen during #123 work was not confirmed; this follows the load hypothesis).
    const plan = formalPlan(fake, {series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 2}], timeoutMs: 60000});
    const {bytes, freeze} = registration(plan);
    const output = join(root, 'run');
    const result = await runGh51FormalRun({planBytes: bytes, freeze, runId: 'formal-1', cwd: root, outputDir: output});
    const evidence = JSON.parse(await readFile(join(output, 'cold-0.jsonl.processes.json'), 'utf8'));
    // On failure the message names every attempt's reasons and process statuses.
    const detail = JSON.stringify({result, reasons: evidence.invalidReasons, records: evidence.processRecords?.map(x => [x.group, x.status, x.treeCleanup])});
    assert.deepEqual(statuses(result), [['cold', 'defer', 2, 0]], detail);
    assert.equal(evidence.blockValid, false, detail);
    assert.match(evidence.invalidReasons.join(';'), /frame/i, detail);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-13 AC-16: every item of gh51-formal-v1 makes an attempt invalid on its own, with its reason.
test('GH-51 AC-13: each item of the validity rule invalidates the attempt', {timeout: 60000}, async () => {
  const cases = [
    [{data: {warmup: 1}}, /warm-up count/],
    [{data: {replayPass: false}}, /replay/],
    [{data: {hasPixels: false}}, /pixels/],
    [{data: {metrics: {'frame-ms': -1, 'prepare-ms': 1}}}, /frame-ms/],
    [{data: {metrics: {'prepare-ms': 1}}}, /frame-ms/],
    [{data: {group: 'pass-off'}}, /collector output/],
    [{data: {workload: 'hud'}}, /collector output/],
    [{status: 'exit-failed', exitCode: 1}, /process exit-failed/],
  ];
  for (const [change, reason] of cases) {
    const root = await mkdtemp(join(tmpdir(), 'gh51-formal-rule-'));
    try {
      const {evidence, samples} = await fakeRun(root, {control: (attempt, group) => attempt === 0 && group === 'pass-on' ? change : {}});
      const first = await evidence('cold-0');
      assert.equal(first.blockValid, false, JSON.stringify(change));
      assert.match(first.invalidReasons.join(';'), reason, JSON.stringify(change));
      assert.ok((await samples('cold-0')).every(x => x.status !== 'ok'), JSON.stringify(change));
      assert.equal((await evidence('cold-1')).blockValid, true, JSON.stringify(change));
    } finally { await rm(root, {recursive: true, force: true}); }
  }
  // The isolation record taken after the groups must equal the one taken before.
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-isolation-'));
  try {
    let probes = 0;
    const {evidence} = await fakeRun(root, {isolationProbe: async () => ({method: 'windows-job', runnerSha256: probes++ === 1 ? 'f'.repeat(64) : 'e'.repeat(64)})});
    assert.equal((await evidence('cold-0')).blockValid, false);
    assert.match((await evidence('cold-0')).invalidReasons.join(';'), /isolation changed/);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-12 AC-13: with a fixed section every collector must report the fixed clean commit and browser, and a change of
// the fixed source, inputs or external files stops the run for good: a later invocation starts no attempt.
test('GH-51 AC-13: a fixed environment change stops the run and the stop is kept on resume', {timeout: 60000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-fixed-'));
  try {
    const check = async () => ({applied: true});
    const mismatch = await fakeRun(root, {plan: {fixed: fixedSection}, fixedProbe: {check, recheck: async () => ({source: 'clean', inputs: 'unchanged', external: 'unchanged'})},
      control: (attempt, group) => attempt === 0 && group === 'pass-off' ? {data: {sourceCommit: 'd'.repeat(40)}} : {}, outputDir: join(root, 'mismatch')});
    assert.match((await mismatch.evidence('cold-0')).invalidReasons.join(';'), /collector source/);
    const browser = await fakeRun(root, {plan: {fixed: fixedSection}, fixedProbe: {check, recheck: async () => ({source: 'clean', inputs: 'unchanged', external: 'unchanged'})},
      control: (attempt, group) => attempt === 0 && group === 'pass-off' ? {data: {browser: 'other'}} : {}, outputDir: join(root, 'browser')});
    assert.match((await browser.evidence('cold-0')).invalidReasons.join(';'), /collector browser/);

    let rechecks = 0;
    const recheck = async () => rechecks++ === 0 ? {source: 'clean', inputs: 'changed', external: 'unchanged'} : {source: 'clean', inputs: 'unchanged', external: 'unchanged'};
    const changed = await fakeRun(root, {plan: {fixed: fixedSection}, fixedProbe: {check, recheck}, outputDir: join(root, 'changed')});
    assert.deepEqual(statuses(changed.result), [['cold', 'stopped', 1, 0]]);
    assert.match(changed.result.stopped.reason, /fixed/);
    const stop = JSON.parse(await readFile(join(changed.output, 'run.stopped.json'), 'utf8'));
    assert.deepEqual([stop.series, stop.attempt], ['cold', 0]);
    // The fixed files are back, but the run stays stopped.
    const calls = [];
    const again = await fakeRun(root, {plan: {fixed: fixedSection}, fixedProbe: {check, recheck}, outputDir: join(root, 'changed'), calls});
    assert.deepEqual(statuses(again.result), [['cold', 'stopped', 1, 0]]);
    assert.equal(calls.length, 0);
    assert.equal(existsSync(join(changed.output, 'cold-1.started.json')), false);
    // The attempt evidence names the stop too, so a stop file lost between the two writes is written again on resume.
    assert.match((await changed.evidence('cold-0')).stop, /fixed/);
    await rm(join(changed.output, 'run.stopped.json'));
    const restored = await fakeRun(root, {plan: {fixed: fixedSection}, fixedProbe: {check, recheck}, outputDir: join(root, 'changed'), calls});
    assert.deepEqual(statuses(restored.result), [['cold', 'stopped', 1, 0]]);
    assert.equal(calls.length, 0);
    assert.deepEqual(JSON.parse(await readFile(join(changed.output, 'run.stopped.json'), 'utf8')).attempt, 0);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// ADR 0005 GH-51 AC-16: a group whose process tree cleanup is not confirmed stops the run, so no later attempt runs next to
// a process that may still be alive. Groups that did not run are missing, not failed. A failure with a confirmed cleanup
// only invalidates its attempt.
test('ADR 0005: an unconfirmed cleanup stops the run; groups that did not run are missing', {timeout: 60000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-cleanup-'));
  try {
    const calls = [];
    const control = (attempt, group) => attempt !== 0 ? {} : group === 'pass-off' ? {status: 'timeout', exitCode: null, treeCleanup: 'unverified'}
      : {status: 'not-run', exitCode: null, errorCode: 'prior-job-unverified', stdoutBase64: '', treeCleanup: 'not-started'};
    const {result, output, evidence, samples} = await fakeRun(root, {control, calls});
    assert.deepEqual(statuses(result), [['cold', 'stopped', 1, 0]]);
    assert.equal(calls.length, 1);
    assert.match(result.stopped.reason, /cleanup/);
    assert.ok(existsSync(join(output, 'run.stopped.json')));
    assert.match((await evidence('cold-0')).invalidReasons.join(';'), /cleanup/);
    const rows = await samples('cold-0');
    assert.ok(rows.filter(x => x.group === 'pass-off').every(x => x.status === 'failed'));
    assert.ok(rows.filter(x => x.group !== 'pass-off').every(x => x.status === 'missing' && x.value === null && /not run/.test(x.reason)));

    // The process-tree path cannot confirm the tree after a failed exit, so that stops the run too.
    const tree = await fakeRun(root, {isolationProbe: async () => ({method: 'process-tree'}), outputDir: join(root, 'tree'),
      control: (attempt, group) => attempt === 0 && group === 'pass-on' ? {status: 'exit-failed', exitCode: 1, treeCleanup: 'collector-exited'} : {}});
    assert.deepEqual(statuses(tree.result), [['cold', 'stopped', 1, 0]]);

    // A job-confirmed failure: the failed group is failed, the others keep their values as excluded, and the run goes on.
    const job = await fakeRun(root, {outputDir: join(root, 'job'),
      control: (attempt, group) => attempt === 0 && group === 'pass-on' ? {status: 'exit-failed', exitCode: 1} : {}});
    assert.deepEqual(statuses(job.result), [['cold', 'complete', 3, 2]]);
    const jobRows = await job.samples('cold-0');
    assert.ok(jobRows.filter(x => x.group === 'pass-on').every(x => x.status === 'failed' && x.value === null));
    assert.ok(jobRows.filter(x => x.group !== 'pass-on').every(x => x.status === 'excluded' && Number.isFinite(x.value) && /attempt invalid/.test(x.reason)));
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-13: only one invocation works in an output directory at a time; a live attempt is never taken for an
// interrupted one.
test('GH-51 AC-13: a second invocation on the same output directory is refused while the first runs', {timeout: 60000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-lock-'));
  try {
    const plan = formalPlan(join(root, 'unused.mjs'), {series: [{cache: 'cold', warmup: 0, validTarget: 1, maxAttempts: 1}]});
    const {bytes, freeze} = registration(plan);
    const output = join(root, 'run');
    let release;
    const gate = new Promise(resolve => { release = resolve; });
    let entered;
    const inside = new Promise(resolve => { entered = resolve; });
    const slow = fakeBlock();
    const options = {planBytes: bytes, freeze, runId: 'formal-1', cwd: root, outputDir: output, isolationProbe: jobIsolation, now};
    const first = runGh51FormalRun({...options, blockRunner: async (...args) => { entered(); await gate; return slow(...args); }});
    await inside;
    await assert.rejects(runGh51FormalRun({...options, blockRunner: fakeBlock()}), /lock/i);
    assert.equal(existsSync(join(output, 'cold-0.jsonl')), false);
    release();
    assert.deepEqual(statuses(await first), [['cold', 'complete', 1, 1]]);
    assert.equal(existsSync(join(output, 'run.lock')), false);
    assert.equal(JSON.parse(await readFile(join(output, 'cold-0.jsonl.processes.json'), 'utf8')).blockValid, true);
    // A lock left by an invocation that ended without removing it needs the operator.
    await writeFile(join(output, 'run.lock'), JSON.stringify({pid: 1, startedAt: '2026-01-01T00:00:00.000Z'}));
    await assert.rejects(runGh51FormalRun({...options, blockRunner: fakeBlock()}), /lock/i);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-13: work that can fail for a fixed cause (the isolation probe, the public path check of the isolation record)
// happens before the start marker, so it does not use up an attempt. A private path found after the groups ran makes the
// attempt invalid without the private text and stops the run.
test('GH-51 AC-13: checks before an attempt leave no start marker; a private path after the groups stops the run', {timeout: 60000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-before-'));
  try {
    await assert.rejects(fakeRun(root, {isolationProbe: async () => { throw new Error('helper not built'); }, outputDir: join(root, 'probe')}), /helper not built/);
    assert.equal(existsSync(join(root, 'probe', 'cold-0.started.json')), false);
    assert.equal(existsSync(join(root, 'probe', 'run.lock')), false);
    const privacy = {home: 'Q:\\Users\\private-person', user: 'private-person'};
    await assert.rejects(fakeRun(root, {publicCheck: true, privacy, outputDir: join(root, 'isolation'),
      isolationProbe: async () => ({method: 'windows-job', runnerPath: 'Q:\\Users\\private-person\\runner.dll'})}), /private path/);
    assert.equal(existsSync(join(root, 'isolation', 'cold-0.started.json')), false);
    const stderr = Buffer.from('error at Q:\\Users\\private-person\\x.mjs').toString('base64');
    const after = await fakeRun(root, {publicCheck: true, privacy, outputDir: join(root, 'after'),
      control: (attempt, group) => attempt === 0 && group === 'pass-on' ? {stderrBase64: stderr} : {}});
    assert.deepEqual(statuses(after.result), [['cold', 'stopped', 1, 0]]);
    assert.match(after.result.stopped.reason, /public/);
    const evidence = await after.evidence('cold-0');
    assert.equal(evidence.blockValid, false);
    assert.match(evidence.invalidReasons.join(';'), /public check failed/);
    for (const name of await readdir(after.output)) {
      const text = await readFile(join(after.output, name), 'utf8');
      assert.ok(!text.includes(stderr) && !/private-person/.test(text), name);
    }
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-16 AC-17: the evidence keeps each collector's readiness and unconfirmed checks, and when the attempt ended.
test('GH-51 AC-16: attempt evidence records the collector readiness and the end time', {timeout: 60000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-ready-'));
  try {
    const {evidence} = await fakeRun(root);
    const first = await evidence('cold-0');
    assert.deepEqual(first.collectors.map(x => [x.group, x.measurementReady, x.unverified]),
      [['pass-off', false, ['focus']], ['pass-on', false, ['focus']], ['manual-optimized', false, ['focus']]]);
    assert.match(first.endedAt, /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-9 AC-16: a wrappers attempt is ready for measurement only when compareWrapperGroups passes on its three
// collector outputs; the collectors alone leave the cross-group wrapper items unverified. Readiness is recorded apart from
// validity: an attempt can be valid and not ready.
test('GH-51 AC-16: a wrappers attempt is ready only when the comparison of its three outputs passes', () => {
  const plan = formalPlan('C:\\fake.mjs', {series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 3}]});
  const classify = change => classifyGh51FormalAttempt(plan, plan.series[0], 0, {isolation: {method: 'windows-job', runnerSha256: 'e'.repeat(64)},
    isolationAfter: 'unchanged', fixedAfter: null, processRecords: gh51BlockOrder(groups, 0).map(group => ({group, status: 'ok', exitCode: 0, stderrBase64: '',
      treeCleanup: 'confirmed', stdoutBase64: Buffer.from(JSON.stringify({...passingWrapperRecord(group), warmup: 0, ...change(group)})).toString('base64')}))});
  const ready = classify(() => ({}));
  assert.equal(ready.blockValid, true);
  assert.deepEqual(ready.readiness, {method: 'compareWrapperGroups', ready: true, status: 'pass', unverified: []});
  assert.ok(ready.collectors.every(x => x.measurementReady === false));
  for (const [change, status] of [
    [group => group === 'pass-on' ? {hostFocus: undefined} : {}, 'fail'],
    [() => ({hostFocus: undefined}), 'defer'],
    [group => group === 'pass-off' ? {featureDifferences: [{feature: 'non-drawn-wrapper-lookup', status: 'unsupported'}]} : {}, 'fail'],
    [group => group === 'pass-on' ? {logical: {...passingWrapperRecord('pass-on').logical, wrappers: null}} : {}, 'fail'],
  ]) {
    const result = classify(change);
    assert.equal(result.blockValid, true);
    assert.equal(result.readiness.ready, false);
    assert.equal(result.readiness.status, status);
  }
  // An invalid attempt is never ready.
  const invalid = classify(group => group === 'pass-on' ? {frameSha256: 'b'.repeat(64)} : {});
  assert.deepEqual([invalid.blockValid, invalid.readiness.ready], [false, false]);
  // Outputs the comparison cannot read leave the attempt not ready, with the comparison recorded as an error.
  const broken = classify(group => group === 'pass-on' ? {group: 'pass-on', logical: {wrappers: {initial: 1}}} : {});
  assert.equal(broken.readiness.ready, false);
});

// GH-51 AC-13: a run can stop after a number of attempts and resume; an attempt that started but left no result counts as
// an invalid attempt and is never repeated. Its groups are missing, not failed.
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
    assert.ok(samples.length > 0 && samples.every(x => x.status === 'missing' && x.value === null && /interrupted/.test(x.reason)));
    // A completed run does nothing more; a different plan cannot continue it.
    assert.deepEqual((await runGh51FormalRun(options)).series.map(x => [x.status, x.attempts]), [['complete', 3]]);
    const other = registration({...plan, timeoutMs: 9000});
    await assert.rejects(runGh51FormalRun({...options, planBytes: other.bytes, freeze: other.freeze}), /plan/i);
    await assert.rejects(runGh51FormalRun({...options, runId: 'formal-2'}), /run/i);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-13: samples written without their evidence (a stop between the two files) are kept aside and the attempt is
// recorded as interrupted; evidence that names another attempt is refused.
test('GH-51 AC-13: a resume sets aside samples without evidence and refuses evidence of another attempt', {timeout: 60000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-orphan-'));
  try {
    const first = await fakeRun(root, {attemptLimit: 1});
    await writeFile(join(first.output, 'cold-1.started.json'), JSON.stringify({attempt: 1}) + '\n');
    await writeFile(join(first.output, 'cold-1.jsonl'), 'partial\n');
    const second = await fakeRun(root);
    assert.deepEqual(statuses(second.result), [['cold', 'complete', 3, 2]]);
    assert.equal(await readFile(join(first.output, 'cold-1.jsonl.orphaned'), 'utf8'), 'partial\n');
    assert.equal((await second.evidence('cold-1')).interrupted, true);

    const other = await fakeRun(root, {attemptLimit: 1, outputDir: join(root, 'other')});
    const path = join(other.output, 'cold-0.jsonl.processes.json');
    await rm(path);
    await writeFile(path, JSON.stringify({...(await first.evidence('cold-0')), attempt: 1}) + '\n');
    await assert.rejects(fakeRun(root, {outputDir: join(root, 'other')}), /evidence/i);
    // Samples of another run next to this run's evidence are refused too.
    const third = await fakeRun(root, {attemptLimit: 1, outputDir: join(root, 'third')});
    const samplesPath = join(third.output, 'cold-0.jsonl');
    const text = await readFile(samplesPath, 'utf8');
    await rm(samplesPath);
    await writeFile(samplesPath, text.replace('"runId":"formal-1"', '"runId":"formal-9"'));
    await assert.rejects(fakeRun(root, {outputDir: join(root, 'third')}), /another run/);
  } finally { await rm(root, {recursive: true, force: true}); }
});

test('GH-51 AC-12: a formal run without a fixed section is refused when fixed is required', async () => {
  const plan = formalPlan('C:\\fake.mjs');
  const {bytes, freeze} = registration(plan);
  await assert.rejects(runGh51FormalRun({planBytes: bytes, freeze, runId: 'formal-1', cwd: tmpdir(), outputDir: join(tmpdir(), 'gh51-unused'), requireFixed: true}), /fixed/i);
});

// The CLI always requires the fixed section and checks the public paths. It refuses node options, a usage error and a
// temporary directory inside the user's home.
test('GH-51 AC-12: the formal CLI refuses node options, bad arguments and a temporary directory in the home directory', () => {
  const cli = fileURLToPath(new URL('../tools/run-gh51-formal.mjs', import.meta.url));
  const neutral = windows ? 'C:\\gh51-neutral-temp' : '/var/tmp';
  const env = {...process.env, TEMP: neutral, TMP: neutral, TMPDIR: neutral};
  const options = cli => spawnSync(process.execPath, ['--no-warnings', cli], {encoding: 'utf8', env});
  const withOptions = options(cli);
  assert.notEqual(withOptions.status, 0);
  assert.match(withOptions.stderr, /node options/i);
  const usage = spawnSync(process.execPath, [cli, 'plan.json'], {encoding: 'utf8', env});
  assert.notEqual(usage.status, 0);
  assert.match(usage.stderr, /Usage/);
  const homeTemp = join(homedir(), 'gh51-temp');
  const inHome = spawnSync(process.execPath, [cli, 'plan.json', 'freeze.json', 'formal-1', 'out'], {encoding: 'utf8',
    env: {...process.env, TEMP: homeTemp, TMP: homeTemp, TMPDIR: homeTemp}});
  assert.notEqual(inHome.status, 0);
  assert.match(inHome.stderr, /neutral directory/);
});

// GH-51 AC-15: the collector reads the warm-up count strictly before it starts a browser.
test('GH-51 AC-15: the collector refuses a malformed warm-up count', () => {
  for (const args of [['pass-off', 'wrappers', '01'], ['pass-off', 'wrappers', '1001'], ['pass-off', 'wrappers', '-1'], ['pass-off', 'wrappers', '2', 'extra']]) {
    const result = spawnSync(process.execPath, [runner, 'browser.exe', 'missing-playwright.mjs', '-', ...args], {encoding: 'utf8'});
    assert.notEqual(result.status, 0, args.join(' '));
    assert.match(result.stderr, /Usage/, args.join(' '));
  }
  // Without a group the collector measures every workload once and takes no warm-up.
  const noGroup = spawnSync(process.execPath, [runner, 'browser.exe', 'missing-playwright.mjs', '-', '', 'wrappers', '2'], {encoding: 'utf8'});
  assert.notEqual(noGroup.status, 0);
  assert.match(noGroup.stderr, /Usage/);
});

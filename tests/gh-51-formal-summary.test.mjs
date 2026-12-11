import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import {fileURLToPath} from 'node:url';
import {mkdtemp, readFile, rm, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {decideGh51FormalCandidates, summarizeGh51FormalRun} from '../tools/gh51-formal-summary.mjs';
import {gh51FormalValidityRule, runGh51FormalRun, verifyGh51FormalPlan} from '../tools/gh51-formal.mjs';
import {authenticateGh51Registration} from '../tools/gh51-registration.mjs';
import {gh51BlockOrder, readGh51RawSamples, writeGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {passingWrapperRecord} from './gh-51-wrapper-record.mjs';

const groups = ['pass-off', 'pass-on', 'manual-optimized'];
const target = {engine: 'threejs', workload: 'wrappers', stage: 'display'};
const runner = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
const threshold = (metric, extra) => ({metric, unit: 'ms', direction: 'lower-is-better', denominator: 'none', thresholdUnit: 'ms',
  noise: {value: 0.5, unit: 'ms', method: 'test value'}, ...extra});
// GH-51 AC-3 AC-11: every comparison states its side cost: a cap on a MorphUI candidate's input read and parse, or not
// applicable for the manual group, which reads no input.
const sideCost = {metric: 'read-parse-ms', unit: 'ms', group: 'pass-on', statistic: 'p50', cap: 16.7, cache: 'cold', method: 'one 60 Hz frame; policy value, not set from data'};
const noInput = {status: 'not-applicable', reason: 'the manual group reads no input'};
const comparison = candidate => ({kind: 'pass', baseline: 'pass-off', candidate,
  sideCost: candidate === 'manual-optimized' ? noInput : {...sideCost, group: candidate},
  primary: threshold('frame-ms', {workload: 'wrappers', minimumGain: 1, maxRegression: 1}),
  guardrails: [threshold('prepare-ms', {maxRegression: 1, statistic: 'p50'})]});
const decisionTarget = {tfm: 'browser-esm', hostRuntime: 'Edge 158.0.4370.61'};
const fixedSection = {source: {commit: 'c'.repeat(40)}, inputs: [], external: [], environment: {browser: {status: 'observed', value: 'fake'}}};

function plan(overrides = {}) {
  return {kind: 'formal', target, groups,
    commands: Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: [runner, 'b.exe', 'p.mjs', '-', group]}])),
    metrics: [{name: 'frame-ms', unit: 'ms', direction: 'lower-is-better'}, {name: 'prepare-ms', unit: 'ms', direction: 'lower-is-better'}],
    timeoutMs: 10000,
    series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 4}, {cache: 'warm', warmup: 2, validTarget: 2, maxAttempts: 3}],
    validity: gh51FormalValidityRule,
    runs: {count: 2, minIntervalMinutes: 30, ids: ['formal-1', 'formal-2']},
    comparisons: [comparison('pass-on'), comparison('manual-optimized')],
    rationale: {pilot: [{ref: 'docs/benchmarks/gh-51/pilot-2026-12-11.json', sha256: 'd'.repeat(64)}], warmup: 'test', p95: 'test'},
    decision: {target: decisionTarget, affectedTargets: [decisionTarget], series: ['cold', 'warm']},
    conformance: {status: 'passed', evidence: [{ref: 'docs/benchmarks/gh-51/conformance.json', sha256: 'c'.repeat(64)}]},
    fixed: fixedSection,
    ...overrides};
}

const commit = 'a'.repeat(40);
function freezeFor(bytes, timestamp = '2026-01-01T00:00:00Z') {
  return {planId: createHash('sha256').update(bytes).digest('hex'), commit, timestamp,
    planUrl: `https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/formal.json`,
    recordUrl: 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456'};
}
// Registration evidence as authenticateGh51Registration returns it, from GitHub responses held in the test.
async function authenticate(bytes, freeze, start) {
  const responses = {
    'repos/gze1206/morph-ui/issues/comments/456': {id: 456, html_url: freeze.recordUrl, issue_url: 'https://api.github.com/repos/gze1206/morph-ui/issues/123',
      created_at: freeze.timestamp, updated_at: freeze.timestamp, user: {login: 'gze1206'}, author_association: 'OWNER', body: `계획 ID: ${freeze.planId}\n계획: ${freeze.planUrl}`},
    [`repos/gze1206/morph-ui/contents/docs/benchmarks/gh-51/formal.json?ref=${commit}`]: {type: 'file', path: 'docs/benchmarks/gh-51/formal.json', encoding: 'base64', content: bytes.toString('base64')},
  };
  return (await authenticateGh51Registration(bytes, freeze, start, {api: async path => structuredClone(responses[path])})).evidence;
}

const good = {'pass-off': 10, 'pass-on': 5, 'manual-optimized': 4};
const both = (frame = good) => ({cold: [{frame}, {frame}], warm: [{frame}, {frame}]});
const minutes = (time, n) => new Date(Date.parse(time) + n * 60000).toISOString();

// Writes a run with runGh51FormalRun itself, so the files are exactly what the runner leaves. No process starts: each
// attempt's records come from `attempts[series][k]` ({frame per group, valid: false for a frame mismatch}). Every attempt
// ends five minutes after the start. The plan names this host's node and runner paths, and the registration evidence
// carries the plan, so the runner's public check would refuse it here; the run is written without it and `publicCheck`
// only sets run.json's record of the check, which is all the summary reads.
async function writeRun(root, name, {bytes, freeze = freezeFor(bytes), runId, start, attempts, registered = true, ready = true, publicCheck = true, attemptLimit = Infinity}) {
  const outputDir = join(root, 'docs/benchmarks/gh-51', name);
  const begin = {planId: freeze.planId, timestamp: start};
  const blockRunner = async (blockGroups, attempt, commands) => gh51BlockOrder(blockGroups, attempt).map(group => {
    const warmup = Number(commands[group].args.at(-1));
    const spec = attempts[warmup === 0 ? 'cold' : 'warm'][attempt];
    const base = passingWrapperRecord(group);
    // Not ready: the host focus probe saw Shift+Tab stop on the canvas slot, so the comparison fails.
    const data = {...base, warmup, frameSha256: spec.valid === false && group === 'pass-on' ? 'b'.repeat(64) : 'a'.repeat(64),
      metrics: {...base.metrics, 'frame-ms': spec.frame[group], 'prepare-ms': spec.prepare?.[group] ?? 1,
        ...(spec.read && Object.hasOwn(spec.read, group) ? {'read-ms': spec.read[group]} : {})},
      ...(ready ? {} : {hostFocus: {...base.hostFocus, backward: 'gh51-canvas-slot'}})};
    return {group, status: 'ok', exitCode: 0, stdoutBase64: Buffer.from(JSON.stringify(data)).toString('base64'), stderrBase64: '', treeCleanup: 'confirmed'};
  });
  await runGh51FormalRun({planBytes: bytes, freeze, runId, cwd: root, outputDir, registration: registered ? await authenticate(bytes, freeze, begin) : null,
    isolationProbe: async () => ({method: 'windows-job', runnerSha256: 'e'.repeat(64)}),
    blockRunner, fixedProbe: {check: async () => ({applied: true}), recheck: async () => ({source: 'clean', inputs: 'unchanged', external: 'unchanged'})},
    start: begin, now: () => minutes(start, 5), attemptLimit});
  if (publicCheck) {
    const runFile = join(outputDir, 'run.json');
    await writeFile(runFile, JSON.stringify({...JSON.parse(await readFile(runFile, 'utf8')), publicCheck: {applied: true}}) + '\n');
  }
  return {dir: outputDir, runRef: `docs/benchmarks/gh-51/${name}`};
}
const summarize = (bytes, {dir, runRef}, freeze = freezeFor(bytes)) => summarizeGh51FormalRun({planBytes: bytes, freeze, runDir: dir, runRef});

test('GH-51 AC-18: a formal plan registers the decision targets, judged series, conformance evidence and run IDs', () => {
  assert.doesNotThrow(() => verifyGh51FormalPlan(plan()));
  for (const [override, message] of [[{decision: undefined}, /decision/], [{conformance: undefined}, /conformance/],
    [{decision: {target: decisionTarget, affectedTargets: [], series: ['cold']}}, /decision/],
    [{decision: {target: decisionTarget, affectedTargets: [decisionTarget], series: ['hot']}}, /decision/],
    [{conformance: {status: 'passed', evidence: []}}, /conformance/],
    [{conformance: {status: 'maybe', evidence: []}}, /conformance/],
    [{runs: {count: 2, minIntervalMinutes: 30}}, /formal runs/],
    [{runs: {count: 2, minIntervalMinutes: 30, ids: ['formal-1']}}, /formal runs/],
    [{runs: {count: 2, minIntervalMinutes: 30, ids: ['formal-1', 'formal-1']}}, /formal runs/],
    [{runs: {count: 2, minIntervalMinutes: 30, ids: ['formal-1', 'run-2']}}, /formal runs/]]) {
    assert.throws(() => verifyGh51FormalPlan(plan(override)), message, JSON.stringify(override));
  }
  assert.doesNotThrow(() => verifyGh51FormalPlan(plan({conformance: {status: 'unverified', evidence: []}})));
});

test('GH-51 AC-18: the runner refuses a run ID the plan does not register', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-ids-'));
  try {
    const bytes = Buffer.from(JSON.stringify(plan()));
    await assert.rejects(writeRun(root, 'run-9', {bytes, runId: 'formal-9', start: '2026-01-01T01:00:00.000Z', attempts: both()}), /not registered/);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-17: valid sample counts, ceil(p x n) p50 and p95, paired differences and the registered criteria, per series.
test('GH-51 AC-17: a formal run summary reports each series with the registered criteria and its files', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-summary-'));
  try {
    const bytes = Buffer.from(JSON.stringify(plan()));
    const run = await writeRun(root, 'run-1', {bytes, runId: 'formal-1', start: '2026-01-01T01:00:00.000Z',
      attempts: {cold: [{frame: good}, {frame: good, valid: false}, {frame: {...good, 'pass-on': 7}}], warm: [{frame: good}, {frame: good}]}});
    const summary = await summarize(bytes, run);
    assert.equal(summary.planId, createHash('sha256').update(bytes).digest('hex'));
    assert.equal(summary.runId, 'formal-1');
    assert.deepEqual(summary.problems, []);
    assert.equal(summary.usable, true);
    assert.equal(summary.end, '2026-01-01T01:05:00.000Z');
    assert.deepEqual(summary.series.map(x => [x.cache, x.status, x.attempts, x.valid]), [['cold', 'complete', 3, 2], ['warm', 'complete', 2, 2]]);
    assert.equal(summary.files[0].ref, 'docs/benchmarks/gh-51/run-1/run.json');
    assert.equal(summary.files.length, 11);
    assert.ok(summary.files.every(x => x.ref.startsWith('docs/benchmarks/gh-51/run-1/') && /^[0-9a-f]{64}$/.test(x.sha256)));
    const cold = summary.comparisons.find(x => x.series === 'cold' && x.candidate === 'pass-on');
    assert.deepEqual(cold.criteria, comparison('pass-on'));
    assert.equal(cold.primary.attempts, 3);
    assert.deepEqual(cold.primary.excludedBlocks, [1]);
    assert.deepEqual(cold.primary.groups['pass-on'], {n: 2, p50: 5, p95: 7});
    assert.deepEqual(cold.primary.difference, {n: 2, p50: 3, p95: 5});
    // Guardrails are summarized as regressions: candidate minus baseline for a lower-is-better metric.
    assert.equal(cold.guards['prepare-ms'].direction, 'higher-is-better');
    assert.deepEqual(cold.guards['prepare-ms'].difference, {n: 2, p50: 0, p95: 0});
    assert.equal(summary.comparisons.length, 4);
    await assert.rejects(summarizeGh51FormalRun({planBytes: Buffer.from(JSON.stringify(plan({timeoutMs: 9000}))), freeze: freezeFor(bytes), runDir: run.dir, runRef: run.runRef}), /plan/i);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-13 AC-17: the summary applies the registered validity rule again to the process records in the evidence, so
// evidence and samples edited together are refused, and checks the order and the files.
test('GH-51 AC-17: the summary recomputes each attempt from its process records', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-recompute-'));
  try {
    const bytes = Buffer.from(JSON.stringify(plan()));
    const planId = createHash('sha256').update(bytes).digest('hex');
    const attempts = {cold: [{frame: good}, {frame: good, valid: false}, {frame: good}], warm: [{frame: good}, {frame: good}]};
    const evidencePath = (run, name) => join(run.dir, `${name}.jsonl.processes.json`);
    const edit = async (run, name, change) => {
      const evidence = JSON.parse(await readFile(evidencePath(run, name), 'utf8'));
      change(evidence);
      await writeFile(evidencePath(run, name), JSON.stringify(evidence) + '\n');
    };
    // The invalid attempt turned valid: evidence and samples agree with each other, not with the process records.
    const forged = await writeRun(root, 'forged', {bytes, runId: 'formal-1', start: '2026-01-01T01:00:00.000Z', attempts});
    await edit(forged, 'cold-1', evidence => { evidence.blockValid = true; evidence.invalidReasons = []; });
    const samplesPath = join(forged.dir, 'cold-1.jsonl');
    const {samples} = await readGh51RawSamples(samplesPath, {sha256: createHash('sha256').update(await readFile(samplesPath)).digest('hex'), planId, runId: 'formal-1'});
    await rm(samplesPath);
    await writeGh51RawSamples(samplesPath, {planId, runId: 'formal-1'}, samples.map(({reason, ...sample}) => ({...sample, status: 'ok'})));
    await assert.rejects(summarize(bytes, forged), /process records/);
    // Valid evidence without its collector readiness.
    const noCollectors = await writeRun(root, 'collectors', {bytes, runId: 'formal-1', start: '2026-01-01T01:00:00.000Z', attempts});
    await edit(noCollectors, 'cold-0', evidence => { delete evidence.collectors; });
    await assert.rejects(summarize(bytes, noCollectors), /process records/);
    // Evidence naming another permutation order.
    const order = await writeRun(root, 'order', {bytes, runId: 'formal-1', start: '2026-01-01T01:00:00.000Z', attempts});
    await edit(order, 'cold-0', evidence => { evidence.order = gh51BlockOrder(groups, 1); });
    await assert.rejects(summarize(bytes, order), /evidence/i);
    // Missing evidence.
    const missing = await writeRun(root, 'missing', {bytes, runId: 'formal-1', start: '2026-01-01T01:00:00.000Z', attempts});
    await rm(evidencePath(missing, 'cold-0'));
    await assert.rejects(summarize(bytes, missing), /evidence/i);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-14 AC-17: every condition that keeps a run out of a decision makes it unusable with its reason.
test('GH-51 AC-14: a run is unusable without verified registration, fixed files, public check, a finished record or ready collectors', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-usable-'));
  try {
    const bytes = Buffer.from(JSON.stringify(plan()));
    const start = '2026-01-01T01:00:00.000Z';
    const make = (name, options = {}) => writeRun(root, name, {bytes, runId: 'formal-1', start, attempts: both(), ...options});
    const problems = async (run, planBytes = bytes, freeze) => (await summarize(planBytes, run, freeze)).problems.join('; ');
    const editJson = async (path, change) => { const value = JSON.parse(await readFile(path, 'utf8')); change(value); await writeFile(path, JSON.stringify(value) + '\n'); };

    assert.equal(await problems(await make('ok')), '');
    assert.match(await problems(await make('unregistered', {registered: false})), /registration not authenticated/);
    // A run.json that only claims authentication, without the GitHub evidence, is not believed.
    const claimed = await make('claimed', {registered: false});
    await editJson(join(claimed.dir, 'run.json'), run => { run.registration = {authenticated: true}; });
    assert.match(await problems(claimed), /registration evidence/);
    // A freeze recorded after the run started does not register it.
    assert.match(await problems(await make('late'), bytes, freezeFor(bytes, '2026-01-01T02:00:00Z')), /registration/);
    const unfixedBytes = Buffer.from(JSON.stringify(plan({fixed: undefined})));
    assert.match(await problems(await writeRun(root, 'nofixed', {bytes: unfixedBytes, runId: 'formal-1', start, attempts: both()}), unfixedBytes), /no fixed section/);
    const notApplied = await make('notapplied');
    await editJson(join(notApplied.dir, 'run.json'), run => { run.fixed = {applied: false}; });
    assert.match(await problems(notApplied), /fixed section not applied/);
    assert.match(await problems(await make('nopublic', {publicCheck: false})), /public path check/);
    const stopped = await make('stopped');
    await writeFile(join(stopped.dir, 'run.stopped.json'), JSON.stringify({reason: 'process cleanup not confirmed', series: 'cold', attempt: 1}) + '\n');
    assert.match(await problems(stopped), /run stopped: process cleanup not confirmed/);
    const locked = await make('locked');
    await writeFile(join(locked.dir, 'run.lock'), '{}\n');
    assert.match(await problems(locked), /run\.lock/);
    const unfinished = await make('unfinished', {attemptLimit: 1});
    assert.match(await problems(unfinished), /series cold did not finish/);
    await writeFile(join(unfinished.dir, 'cold-1.started.json'), '{}\n');
    assert.match(await problems(unfinished), /started without a record/);
    const noEnd = await make('noend');
    await editJson(join(noEnd.dir, 'cold-0.jsonl.processes.json'), evidence => { delete evidence.endedAt; });
    assert.match(await problems(noEnd), /no end time/);
    assert.match(await problems(await make('unready', {ready: false})), /not ready for measurement: compareWrapperGroups fail/);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-18: the decision reads every registered run, measures the interval from the end of the run before, and uses
// the registered conformance status.
test('GH-51 AC-18: formal decisions use every registered run, the run interval and the registered conformance', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-decision-'));
  try {
    let made = 0;
    const runs = async (planOverrides, specs) => {
      const bytes = Buffer.from(JSON.stringify(plan(planOverrides)));
      const summaries = [];
      for (const [index, {start, frame = good, registered = true}] of specs.entries()) {
        const run = await writeRun(root, `run-${made++}`, {bytes, runId: `formal-${index + 1}`, start, attempts: both(frame), registered});
        summaries.push(await summarize(bytes, run));
      }
      return {bytes, summaries};
    };
    const spaced = await runs({}, [{start: '2026-01-01T01:00:00.000Z'}, {start: '2026-01-01T02:00:00.000Z'}]);
    const decided = decideGh51FormalCandidates({planBytes: spaced.bytes, summaries: spaced.summaries});
    assert.deepEqual(decided.decisions.map(x => [x.series, x.candidate, x.decision]),
      [['cold', 'pass-on', 'adopt'], ['cold', 'manual-optimized', 'adopt'], ['warm', 'pass-on', 'adopt'], ['warm', 'manual-optimized', 'adopt']]);
    assert.deepEqual(decided.decisions[0].runs, ['formal-1', 'formal-2']);
    assert.deepEqual(decided.missingRuns, []);
    // Every file of every counted run is named with its hash, run.json included.
    assert.deepEqual(decided.files.map(x => x.runId), ['formal-1', 'formal-2']);
    assert.ok(decided.files.every(x => x.files.some(file => file.ref.endsWith('/run.json'))));
    // Supplied out of order, the runs are taken in start order.
    assert.deepEqual(decideGh51FormalCandidates({planBytes: spaced.bytes, summaries: spaced.summaries.toReversed()}).decisions.map(x => x.decision), Array(4).fill('adopt'));
    // A registered run left out is missing, and the decision defers.
    const partial = decideGh51FormalCandidates({planBytes: spaced.bytes, summaries: [spaced.summaries[0]]});
    assert.deepEqual(partial.missingRuns, ['formal-2']);
    assert.ok(partial.decisions.every(x => x.decision === 'defer' && x.reasons.includes('insufficient-evidence')));
    // Another plan, a repeated run and an unregistered run are refused.
    assert.throws(() => decideGh51FormalCandidates({planBytes: Buffer.from(JSON.stringify(plan({timeoutMs: 9000}))), summaries: spaced.summaries}), /plan/i);
    assert.throws(() => decideGh51FormalCandidates({planBytes: spaced.bytes, summaries: [spaced.summaries[0], spaced.summaries[0]]}), /run/i);
    assert.throws(() => decideGh51FormalCandidates({planBytes: spaced.bytes, summaries: [{...spaced.summaries[1], runId: 'formal-9'}]}), /not registered/);

    // Run 2 started 15 minutes after run 1 ended (the plan requires 30): it is not counted.
    const crowded = await runs({}, [{start: '2026-01-01T01:00:00.000Z'}, {start: '2026-01-01T01:20:00.000Z'}]);
    const crowdedDecision = decideGh51FormalCandidates({planBytes: crowded.bytes, summaries: crowded.summaries});
    assert.deepEqual(crowdedDecision.excludedRuns, [{runId: 'formal-2', reason: 'started 15 minutes after formal-1 ended; the plan requires 30'}]);
    assert.ok(crowdedDecision.decisions.every(x => x.decision === 'defer'));
    // The interval runs from whichever run ran before, counted or not: run 2 is unusable but still ran.
    const three = {runs: {count: 3, minIntervalMinutes: 30, ids: ['formal-1', 'formal-2', 'formal-3']}};
    const rested = await runs(three, [{start: '2026-01-01T01:00:00.000Z'}, {start: '2026-01-01T01:45:00.000Z', registered: false}, {start: '2026-01-01T01:51:00.000Z'}]);
    const restedDecision = decideGh51FormalCandidates({planBytes: rested.bytes, summaries: rested.summaries});
    assert.deepEqual(restedDecision.excludedRuns, [{runId: 'formal-2', reason: 'registration not authenticated'},
      {runId: 'formal-3', reason: 'started 1 minutes after formal-2 ended; the plan requires 30'}]);

    // Unverified conformance defers; failed conformance rejects.
    for (const [status, expected] of [['unverified', 'defer'], ['failed', 'reject']]) {
      const result = await runs({conformance: {status, evidence: []}}, [{start: '2026-01-01T01:00:00.000Z'}, {start: '2026-01-01T02:00:00.000Z'}]);
      assert.ok(decideGh51FormalCandidates({planBytes: result.bytes, summaries: result.summaries}).decisions.every(x => x.decision === expected), status);
    }
    // A primary regression rejects that candidate only.
    const slow = await runs({}, [{start: '2026-01-01T01:00:00.000Z', frame: {...good, 'pass-on': 12}}, {start: '2026-01-01T02:00:00.000Z', frame: {...good, 'pass-on': 12}}]);
    const rejected = decideGh51FormalCandidates({planBytes: slow.bytes, summaries: slow.summaries});
    assert.equal(rejected.decisions.find(x => x.series === 'cold' && x.candidate === 'pass-on').decision, 'reject');
    assert.equal(rejected.decisions.find(x => x.series === 'cold' && x.candidate === 'manual-optimized').decision, 'adopt');
  } finally { await rm(root, {recursive: true, force: true}); }
});

test('GH-51 AC-18: the formal summary CLI prints the run summaries and the decision', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-cli-'));
  try {
    const bytes = Buffer.from(JSON.stringify(plan()));
    await writeFile(join(root, 'plan.json'), bytes);
    await writeFile(join(root, 'freeze.json'), JSON.stringify(freezeFor(bytes)));
    await writeRun(root, 'run-1', {bytes, runId: 'formal-1', start: '2026-01-01T01:00:00.000Z', attempts: both()});
    await writeRun(root, 'run-2', {bytes, runId: 'formal-2', start: '2026-01-01T02:00:00.000Z', attempts: both()});
    const cli = fileURLToPath(new URL('../tools/summarize-gh51-formal.mjs', import.meta.url));
    const output = JSON.parse(execFileSync(process.execPath, [cli, 'plan.json', 'freeze.json', 'docs/benchmarks/gh-51/run-1', 'docs/benchmarks/gh-51/run-2/'], {cwd: root, encoding: 'utf8'}));
    assert.deepEqual(output.summaries.map(x => x.runId), ['formal-1', 'formal-2']);
    assert.ok(output.summaries[1].files.every(x => x.ref.startsWith('docs/benchmarks/gh-51/run-2/')));
    assert.ok(output.decision.decisions.every(x => x.decision === 'adopt'));
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-3 AC-18: the summary takes read-ms + parse-ms from the candidate's collector output in each valid attempt, and
// the decision applies the cap.
const capped = () => [comparison('pass-on'), comparison('manual-optimized')];

// GH-51 AC-13: the two warm pilots whose results set the warm-up policy (pilot-20261212w, pilot-20261212w60) were seen
// before the rules; their values, including the iteration-60 values of the second, cannot be the formal plan's basis.
test('GH-51 AC-13: a formal plan cannot cite the warm pilots seen before the warm-up policy', () => {
  const cite = ref => plan({rationale: {pilot: [{ref, sha256: 'd'.repeat(64)}], warmup: 'test', p95: 'test'}});
  assert.doesNotThrow(() => verifyGh51FormalPlan(cite('docs/benchmarks/gh-51/pilot-20261213w/warm-summary.json')));
  for (const ref of ['docs/benchmarks/gh-51/pilot-20261212w/warm-summary.json', 'docs/benchmarks/gh-51/pilot-20261212w60/warm-summary.json',
    'docs/benchmarks/gh-51/pilot-20261212w60/block-0.jsonl', 'docs/benchmarks/gh-51/pilot-2026-12-12-warm.json', 'docs/benchmarks/gh-51/pilot-2026-12-12-warm60.json']) {
    assert.throws(() => verifyGh51FormalPlan(cite(ref)), /pilot/i, ref);
  }
});

test('GH-51 AC-11: a formal plan states the side cost of every comparison', () => {
  assert.doesNotThrow(() => verifyGh51FormalPlan(plan({comparisons: capped()})));
  const without = ({sideCost: _, ...rest}) => rest;
  for (const comparisons of [
    [without(comparison('pass-on')), comparison('manual-optimized')],
    [comparison('pass-on'), without(comparison('manual-optimized'))],
    // A MorphUI candidate reads input, so its side cost is always applicable; the manual group has none to cap.
    [{...comparison('pass-on'), sideCost: noInput}],
    [{...comparison('manual-optimized'), sideCost: {...sideCost, group: 'manual-optimized'}}],
    [{...comparison('pass-on'), sideCost: {...sideCost, metric: 'read-ms'}}],
    [{...comparison('pass-on'), sideCost: {...sideCost, unit: 's'}}],
    // The cap and its statistic are the registered rule (p50 within 16.7 ms), not values chosen after seeing data, and
    // the side cost is the first-display cost, so it is judged on the cold series.
    [{...comparison('pass-on'), sideCost: {...sideCost, cap: 20}}],
    [{...comparison('pass-on'), sideCost: {...sideCost, statistic: 'p95'}}],
    [{...comparison('pass-on'), sideCost: {...sideCost, cache: 'warm'}}],
    [{...comparison('pass-on'), sideCost: (({cache: _cache, ...rest}) => rest)(sideCost)}],
  ]) assert.throws(() => verifyGh51FormalPlan(plan({comparisons})), /side cost/i, JSON.stringify(comparisons.map(x => x.sideCost)));
  // A plan without a cold series has nowhere to measure the side cost.
  assert.throws(() => verifyGh51FormalPlan(plan({comparisons: capped(), series: [{cache: 'warm', warmup: 2, validTarget: 2, maxAttempts: 3}],
    decision: {target: decisionTarget, affectedTargets: [decisionTarget], series: ['warm']}})), /side cost/i);
});

test('GH-51 AC-3: the formal summary reports the candidate side cost of valid attempts', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-side-'));
  try {
    const bytes = Buffer.from(JSON.stringify(plan({comparisons: capped()})));
    // Cold: attempt 1 is invalid and its value is not used. Warm: attempt 0 reports a negative read, which is not a value.
    const run = await writeRun(root, 'run-1', {bytes, runId: 'formal-1', start: '2026-01-01T01:00:00.000Z',
      attempts: {cold: [{frame: good, read: {'pass-on': 3}}, {frame: good, valid: false, read: {'pass-on': 50}}, {frame: good, read: {'pass-on': 5}}],
        warm: [{frame: good, read: {'pass-on': -5}}, {frame: good}]}});
    const summary = await summarize(bytes, run);
    const cold = summary.comparisons.find(x => x.series === 'cold' && x.candidate === 'pass-on');
    // read-ms + parse-ms (1): 4 and 6.
    assert.deepEqual(cold.sideCost, {planId: summary.planId, runId: 'formal-1', scope: {...target, cache: 'cold'}, group: 'pass-on', metric: 'read-parse-ms',
      unit: 'ms', stats: {n: 2, p50: 4, p95: 6}});
    // The side cost is judged on the cold series, so the warm row carries the cold values; warm reads are not used.
    const warm = summary.comparisons.find(x => x.series === 'warm' && x.candidate === 'pass-on');
    assert.deepEqual(warm.sideCost, cold.sideCost);
    // A comparison whose side cost is not applicable carries none.
    assert.equal(Object.hasOwn(summary.comparisons.find(x => x.candidate === 'manual-optimized'), 'sideCost'), false);
  } finally { await rm(root, {recursive: true, force: true}); }
});

test('GH-51 AC-18: formal decisions reject a candidate over its side-cost cap and defer one without the measurement', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-side-decision-'));
  try {
    const bytes = Buffer.from(JSON.stringify(plan({comparisons: capped()})));
    let made = 0;
    const write = async (coldRead, warmRead) => {
      const summaries = [];
      for (const [index, start] of ['2026-01-01T01:00:00.000Z', '2026-01-01T02:00:00.000Z'].entries()) {
        const attempts = {cold: [{frame: good, read: coldRead}, {frame: good, read: coldRead}], warm: [{frame: good, read: warmRead}, {frame: good, read: warmRead}]};
        summaries.push(await summarize(bytes, await writeRun(root, `run-${made++}`, {bytes, runId: `formal-${index + 1}`, start, attempts})));
      }
      return summaries;
    };
    const decide = summaries => Object.fromEntries(decideGh51FormalCandidates({planBytes: bytes, summaries}).decisions
      .map(x => [`${x.series} ${x.candidate}`, [x.decision, x.reasons]]));
    // read-ms + parse-ms: 16.7 is at the cap, 21 is over it.
    const within = await write({'pass-on': 15.7}, {'pass-on': 1});
    assert.deepEqual(decide(within)['cold pass-on'], ['adopt', ['thresholds-met']]);
    // The warm decision judges the side cost on the cold series: a cold value over the cap rejects it, and a warm value
    // over the cap does not.
    const over = decide(await write({'pass-on': 20}, {'pass-on': 1}));
    assert.deepEqual(over['cold pass-on'], ['reject', ['side-cost-exceeded']]);
    assert.deepEqual(over['warm pass-on'], ['reject', ['side-cost-exceeded']]);
    assert.deepEqual(over['cold manual-optimized'], ['adopt', ['thresholds-met']]);
    const warmOver = decide(await write({'pass-on': 1}, {'pass-on': 20}));
    assert.deepEqual(warmOver['warm pass-on'], ['adopt', ['thresholds-met']]);
    // A summary that gives a side cost to a comparison without a cap is refused.
    const extra = within.map(summary => ({...summary, comparisons: summary.comparisons.map(row =>
      row.candidate === 'manual-optimized' ? {...row, sideCost: summary.comparisons.find(x => x.candidate === 'pass-on').sideCost} : row)}));
    assert.throws(() => decide(extra), /side cost/i);
    // A ready MorphUI collector always reports its input cost, so a summary without the side cost is one made without it:
    // the decision defers.
    const without = within.map(summary => ({...summary, comparisons: summary.comparisons.map(({sideCost: _, ...row}) => row)}));
    assert.deepEqual(decide(without)['warm pass-on'], ['defer', ['side-cost-unmeasured']]);
  } finally { await rm(root, {recursive: true, force: true}); }
});

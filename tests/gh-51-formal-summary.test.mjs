import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import {fileURLToPath} from 'node:url';
import {mkdir, mkdtemp, rm, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {decideGh51FormalCandidates, summarizeGh51FormalRun} from '../tools/gh51-formal-summary.mjs';
import {gh51FormalValidityRule, verifyGh51FormalPlan} from '../tools/gh51-formal.mjs';
import {gh51BlockOrder, writeGh51RawSamples} from '../tools/phase2-benchmark.mjs';

const groups = ['pass-off', 'pass-on', 'manual-optimized'];
const target = {engine: 'threejs', workload: 'wrappers', stage: 'display'};
const threshold = (metric, extra) => ({metric, unit: 'ms', direction: 'lower-is-better', denominator: 'none', thresholdUnit: 'ms',
  noise: {value: 0.5, unit: 'ms', method: 'test value'}, ...extra});
const comparison = candidate => ({kind: 'pass', baseline: 'pass-off', candidate,
  primary: threshold('frame-ms', {workload: 'wrappers', minimumGain: 1, maxRegression: 1}),
  guardrails: [threshold('prepare-ms', {maxRegression: 1, statistic: 'p50'})]});
const decisionTarget = {tfm: 'browser-esm', hostRuntime: 'Edge 158.0.4370.61'};

function plan(overrides = {}) {
  return {kind: 'formal', target, groups,
    commands: Object.fromEntries(groups.map(group => [group, {file: 'C:\\gh51\\node\\node.exe', args: ['runtimes/threejs/gh51-browser-runner.mjs', 'b.exe', 'p.mjs', '-', group]}])),
    metrics: [{name: 'frame-ms', unit: 'ms', direction: 'lower-is-better'}, {name: 'prepare-ms', unit: 'ms', direction: 'lower-is-better'}],
    timeoutMs: 10000,
    series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 4}, {cache: 'warm', warmup: 2, validTarget: 2, maxAttempts: 3}],
    validity: gh51FormalValidityRule,
    runs: {count: 2, minIntervalMinutes: 30},
    comparisons: [comparison('pass-on'), comparison('manual-optimized')],
    decision: {target: decisionTarget, affectedTargets: [decisionTarget], series: ['cold', 'warm']},
    conformance: {status: 'passed', evidence: [{ref: 'docs/benchmarks/gh-51/conformance.json', sha256: 'c'.repeat(64)}]},
    rationale: {pilot: [{ref: 'docs/benchmarks/gh-51/pilot-2026-12-11.json', sha256: 'd'.repeat(64)}], warmup: 'test', p95: 'test'},
    ...overrides};
}

// Writes a run directory as runGh51FormalRun leaves it. `attempts` lists, per series, each attempt's validity and the
// frame-ms value per group (prepare-ms is 1 for every group). Every attempt ends five minutes after the start.
async function writeRun(dir, planBytes, runId, startTime, attempts, runExtra = {}, {ready = true} = {}) {
  const endedAt = new Date(Date.parse(startTime) + 5 * 60000).toISOString();
  const planId = createHash('sha256').update(planBytes).digest('hex');
  await mkdir(dir, {recursive: true});
  await writeFile(join(dir, 'run.json'), JSON.stringify({runId, start: {planId, timestamp: startTime}, registration: {authenticated: true},
    fixed: {applied: true}, node: {execArgv: [], passed: [], removed: []}, publicCheck: {applied: true}, ...runExtra}) + '\n');
  for (const [cache, list] of Object.entries(attempts)) {
    for (const [attempt, {valid, frame}] of list.entries()) {
      const order = gh51BlockOrder(groups, attempt);
      const samples = order.flatMap((group, position) => ['frame-ms', 'prepare-ms'].map(metric => {
        const value = metric === 'frame-ms' ? frame[group] : 1;
        const sample = {...target, group, block: attempt, position, order, cache, metric, unit: 'ms'};
        return valid ? {...sample, status: 'ok', value} : {...sample, status: 'excluded', value, reason: 'attempt invalid: test'};
      }));
      const output = join(dir, `${cache}-${attempt}.jsonl`);
      await writeGh51RawSamples(output, {planId, runId}, samples);
      await writeFile(output + '.processes.json', JSON.stringify({formal: true, series: cache, warmup: cache === 'cold' ? 0 : 2, attempt, order,
        blockValid: valid, invalidReasons: valid ? [] : ['test'], validity: gh51FormalValidityRule, processRecords: [], endedAt,
        collectors: order.map(group => ({group, measurementReady: ready, unverified: []})), publicCheck: {applied: true, findings: 0}}) + '\n');
    }
  }
  return planId;
}

const good = {'pass-off': 10, 'pass-on': 5, 'manual-optimized': 4};

test('GH-51 AC-18: a formal plan registers the decision targets, judged series and conformance evidence', () => {
  assert.doesNotThrow(() => verifyGh51FormalPlan(plan()));
  for (const override of [{decision: undefined}, {conformance: undefined},
    {decision: {target: decisionTarget, affectedTargets: [], series: ['cold']}},
    {decision: {target: decisionTarget, affectedTargets: [decisionTarget], series: ['hot']}},
    {conformance: {status: 'passed', evidence: []}},
    {conformance: {status: 'maybe', evidence: []}}]) {
    assert.throws(() => verifyGh51FormalPlan(plan(override)), undefined, JSON.stringify(override));
  }
  assert.doesNotThrow(() => verifyGh51FormalPlan(plan({conformance: {status: 'unverified', evidence: []}})));
});

// GH-51 AC-17: valid sample counts, ceil(p x n) p50 and p95, paired differences and the registered criteria, per series.
test('GH-51 AC-17: a formal run summary reports each series with the registered criteria and checks the evidence', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-summary-'));
  try {
    const bytes = Buffer.from(JSON.stringify(plan()));
    const dir = join(root, 'run-1');
    const planId = await writeRun(dir, bytes, 'formal-1', '2026-01-01T00:00:00.000Z', {
      cold: [{valid: true, frame: good}, {valid: false, frame: good}, {valid: true, frame: {...good, 'pass-on': 7}}],
      warm: [{valid: true, frame: good}, {valid: true, frame: good}]});
    const summary = await summarizeGh51FormalRun({planBytes: bytes, runDir: dir, runRef: 'docs/benchmarks/gh-51/run-1'});
    assert.equal(summary.planId, planId);
    assert.equal(summary.runId, 'formal-1');
    assert.equal(summary.usable, true);
    assert.equal(summary.end, '2026-01-01T00:05:00.000Z');
    assert.deepEqual(summary.series.map(x => [x.cache, x.status, x.attempts, x.valid]), [['cold', 'complete', 3, 2], ['warm', 'complete', 2, 2]]);
    assert.equal(summary.files.length, 10);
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

    // Evidence that does not agree with its samples, a missing evidence file or another plan is refused.
    const broken = join(root, 'run-2');
    await writeRun(broken, bytes, 'formal-2', '2026-01-01T00:00:00.000Z', {cold: [{valid: true, frame: good}]});
    await writeFile(join(broken, 'cold-0.jsonl.processes.json'), JSON.stringify({formal: true, series: 'cold', warmup: 0, attempt: 0,
      order: gh51BlockOrder(groups, 0), blockValid: false, invalidReasons: ['x'], validity: gh51FormalValidityRule, processRecords: []}) + '\n');
    await assert.rejects(summarizeGh51FormalRun({planBytes: bytes, runDir: broken, runRef: 'docs/benchmarks/gh-51/run-2'}), /evidence/i);
    await rm(join(broken, 'cold-0.jsonl.processes.json'));
    await assert.rejects(summarizeGh51FormalRun({planBytes: bytes, runDir: broken, runRef: 'docs/benchmarks/gh-51/run-2'}), /evidence/i);
    const other = Buffer.from(JSON.stringify(plan({timeoutMs: 9000})));
    await assert.rejects(summarizeGh51FormalRun({planBytes: other, runDir: dir, runRef: 'docs/benchmarks/gh-51/run-1'}), /plan/i);
    // A run whose registration was not authenticated is summarized but not usable.
    const unauthenticated = join(root, 'run-3');
    await writeRun(unauthenticated, bytes, 'formal-3', '2026-01-01T00:00:00.000Z', {cold: [{valid: true, frame: good}]}, {registration: {authenticated: false}});
    const result = await summarizeGh51FormalRun({planBytes: bytes, runDir: unauthenticated, runRef: 'docs/benchmarks/gh-51/run-3'});
    assert.equal(result.usable, false);
    assert.match(result.problems.join(';'), /registration/);
    // A stopped run, a collector that is not ready for measurement and a lock left behind keep the run out of a decision.
    const stopped = join(root, 'run-4');
    await writeRun(stopped, bytes, 'formal-4', '2026-01-01T00:00:00.000Z', {cold: [{valid: true, frame: good}, {valid: true, frame: good}]});
    await writeFile(join(stopped, 'run.stopped.json'), JSON.stringify({reason: 'process cleanup not confirmed', series: 'cold', attempt: 1}) + '\n');
    await writeFile(join(stopped, 'run.lock'), '{}\n');
    const stoppedProblems = (await summarizeGh51FormalRun({planBytes: bytes, runDir: stopped, runRef: 'docs/benchmarks/gh-51/run-4'})).problems.join(';');
    assert.match(stoppedProblems, /stopped: process cleanup not confirmed/);
    assert.match(stoppedProblems, /lock/);
    const unready = join(root, 'run-5');
    await writeRun(unready, bytes, 'formal-5', '2026-01-01T00:00:00.000Z', {cold: [{valid: true, frame: good}, {valid: true, frame: good}]}, {}, {ready: false});
    const unreadySummary = await summarizeGh51FormalRun({planBytes: bytes, runDir: unready, runRef: 'docs/benchmarks/gh-51/run-5'});
    assert.equal(unreadySummary.usable, false);
    assert.match(unreadySummary.problems.join(';'), /measurementReady/);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-18: the decision reads every independent run separately, keeps runs that started too soon after the previous
// one out of the count, and uses the registered conformance status.
test('GH-51 AC-18: formal decisions use independent runs, the run interval and the registered conformance', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-decision-'));
  try {
    const bytes = Buffer.from(JSON.stringify(plan()));
    const both = frame => ({cold: [{valid: true, frame}, {valid: true, frame}], warm: [{valid: true, frame}, {valid: true, frame}]});
    const summaries = [];
    for (const [index, start, frame] of [[1, '2026-01-01T00:00:00.000Z', good], [2, '2026-01-01T01:00:00.000Z', good], [3, '2026-01-01T01:10:00.000Z', good]]) {
      const dir = join(root, `run-${index}`);
      await writeRun(dir, bytes, `formal-${index}`, start, both(frame));
      summaries.push(await summarizeGh51FormalRun({planBytes: bytes, runDir: dir, runRef: `docs/benchmarks/gh-51/run-${index}`}));
    }
    const decisions = decideGh51FormalCandidates({planBytes: bytes, summaries: summaries.slice(0, 2)});
    assert.deepEqual(decisions.decisions.map(x => [x.series, x.candidate, x.decision]),
      [['cold', 'pass-on', 'adopt'], ['cold', 'manual-optimized', 'adopt'], ['warm', 'pass-on', 'adopt'], ['warm', 'manual-optimized', 'adopt']]);
    assert.deepEqual(decisions.decisions[0].runs, ['formal-1', 'formal-2']);
    // Run 3 started five minutes after run 2 ended (the plan requires 30): only two runs are counted, run 3 is excluded.
    const spaced = decideGh51FormalCandidates({planBytes: bytes, summaries: [summaries[0], summaries[2]]});
    assert.ok(spaced.decisions.every(x => x.decision === 'adopt'));
    const crowded = decideGh51FormalCandidates({planBytes: bytes, summaries});
    assert.deepEqual(crowded.excludedRuns, [{runId: 'formal-3', reason: 'started 5 minutes after formal-2 ended; the plan requires 30'}]);
    assert.ok(crowded.decisions.every(x => x.decision === 'adopt'));
    const onlyCrowded = decideGh51FormalCandidates({planBytes: bytes, summaries: [summaries[1], summaries[2]]});
    assert.ok(onlyCrowded.decisions.every(x => x.decision === 'defer' && x.reasons.includes('insufficient-evidence')));
    // Unverified conformance defers; failed conformance rejects.
    for (const [status, expected] of [['unverified', 'defer'], ['failed', 'reject']]) {
      const other = Buffer.from(JSON.stringify(plan({conformance: {status, evidence: []}})));
      const rows = [];
      for (const index of [1, 2]) {
        const dir = join(root, `${status}-${index}`);
        await writeRun(dir, other, `formal-${index}`, index === 1 ? '2026-01-01T00:00:00.000Z' : '2026-01-01T01:00:00.000Z', both(good));
        rows.push(await summarizeGh51FormalRun({planBytes: other, runDir: dir, runRef: `docs/benchmarks/gh-51/${status}-${index}`}));
      }
      assert.ok(decideGh51FormalCandidates({planBytes: other, summaries: rows}).decisions.every(x => x.decision === expected), status);
    }
    // A guardrail regression rejects the candidate.
    const slow = [];
    for (const index of [1, 2]) {
      const dir = join(root, `slow-${index}`);
      await writeRun(dir, bytes, `formal-${index}`, index === 1 ? '2026-01-01T00:00:00.000Z' : '2026-01-01T01:00:00.000Z', both({...good, 'pass-on': 12}));
      slow.push(await summarizeGh51FormalRun({planBytes: bytes, runDir: dir, runRef: `docs/benchmarks/gh-51/slow-${index}`}));
    }
    const rejected = decideGh51FormalCandidates({planBytes: bytes, summaries: slow});
    assert.equal(rejected.decisions.find(x => x.series === 'cold' && x.candidate === 'pass-on').decision, 'reject');
    assert.equal(rejected.decisions.find(x => x.series === 'cold' && x.candidate === 'manual-optimized').decision, 'adopt');
    // Summaries of another plan, an unusable run or a repeated run ID are refused or left out.
    await assert.rejects(async () => decideGh51FormalCandidates({planBytes: Buffer.from(JSON.stringify(plan({timeoutMs: 9000}))), summaries: summaries.slice(0, 2)}), /plan/i);
    await assert.rejects(async () => decideGh51FormalCandidates({planBytes: bytes, summaries: [summaries[0], summaries[0]]}), /run/i);
    const unusable = {...summaries[1], usable: false, problems: ['registration not authenticated']};
    const withUnusable = decideGh51FormalCandidates({planBytes: bytes, summaries: [summaries[0], unusable]});
    assert.deepEqual(withUnusable.excludedRuns, [{runId: 'formal-2', reason: 'registration not authenticated'}]);
    assert.ok(withUnusable.decisions.every(x => x.decision === 'defer'));
  } finally { await rm(root, {recursive: true, force: true}); }
});

test('GH-51 AC-18: the formal summary CLI prints the run summaries and the decision', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-formal-cli-'));
  try {
    const bytes = Buffer.from(JSON.stringify(plan()));
    await writeFile(join(root, 'plan.json'), bytes);
    const both = {cold: [{valid: true, frame: good}, {valid: true, frame: good}], warm: [{valid: true, frame: good}, {valid: true, frame: good}]};
    await writeRun(join(root, 'docs/benchmarks/gh-51/run-1'), bytes, 'formal-1', '2026-01-01T00:00:00.000Z', both);
    await writeRun(join(root, 'docs/benchmarks/gh-51/run-2'), bytes, 'formal-2', '2026-01-01T01:00:00.000Z', both);
    const cli = fileURLToPath(new URL('../tools/summarize-gh51-formal.mjs', import.meta.url));
    const output = JSON.parse(execFileSync(process.execPath, [cli, 'plan.json', 'docs/benchmarks/gh-51/run-1', 'docs/benchmarks/gh-51/run-2/'], {cwd: root, encoding: 'utf8'}));
    assert.deepEqual(output.summaries.map(x => x.runId), ['formal-1', 'formal-2']);
    assert.ok(output.summaries[1].files.every(x => x.ref.startsWith('docs/benchmarks/gh-51/run-2/')));
    assert.ok(output.decision.decisions.every(x => x.decision === 'adopt'));
  } finally { await rm(root, {recursive: true, force: true}); }
});

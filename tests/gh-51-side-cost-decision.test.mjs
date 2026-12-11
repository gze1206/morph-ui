import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import * as benchmark from '../tools/phase2-benchmark.mjs';

// GH-51 AC-3 AC-18: a registered side-cost cap (the MorphUI candidate's input read and parse) is part of the decision:
// a run over the cap rejects the candidate, and a run without a usable side-cost measurement defers it.
const groups = ['off', 'on'];
const scope = {engine: 'threejs', workload: 'wrappers', stage: 'display', cache: 'warm', metric: 'frame-ms', unit: 'ms'};
const primary = {workload: 'wrappers', metric: 'frame-ms', unit: 'ms', direction: 'lower-is-better', denominator: 'none',
  thresholdUnit: 'ms', noise: {value: 1, unit: 'ms', method: 'pilot'}, minimumGain: 2, maxRegression: 5};
const guard = {metric: 'prepare-ms', unit: 'ms', direction: 'lower-is-better', denominator: 'none',
  thresholdUnit: 'ms', noise: {value: 1, unit: 'ms', method: 'pilot'}, maxRegression: 10, statistic: 'p50'};
const sideCost = {metric: 'read-parse-ms', unit: 'ms', group: 'on', statistic: 'p50', cap: 16.7, method: 'one 60 Hz frame; policy value, not set from data'};
const target = {tfm: 'browser', hostRuntime: 'Edge'};
const plan = {planId: 'a'.repeat(64), groups, scope, target, affectedTargets: [target], validTarget: 2, requiredRuns: 2,
  comparison: {kind: 'pass', baseline: 'off', candidate: 'on', primary, guardrails: [guard], sideCost}};

function summary(runId, metric, direction, values) {
  const metricScope = {...scope, metric};
  const rows = [];
  for (let block = 0; block < 2; block++) {
    const order = benchmark.gh51BlockOrder(groups, block);
    for (const [position, group] of order.entries()) rows.push({...metricScope, group, block, position, order, status: 'ok', value: values[group]});
  }
  return benchmark.gh51PairedSummary({planId: plan.planId, runId}, {groups, baseline: 'off', candidate: 'on', direction, attempts: 2, scope: metricScope}, rows);
}
function run(runId, side = {n: 2, p50: 10, p95: 12}) {
  return {conformant: true, target, evidence: [{ref: `docs/benchmarks/gh-51/${runId}.jsonl`, sha256: createHash('sha256').update(runId).digest('hex')}],
    primary: summary(runId, 'frame-ms', 'lower-is-better', {off: 10, on: 6}),
    guards: {'prepare-ms': summary(runId, 'prepare-ms', 'higher-is-better', {off: 1, on: 1})},
    ...(side === 'absent' ? {} : {sideCost: side && {planId: plan.planId, runId, scope: sideScope, group: 'on', metric: 'read-parse-ms', unit: 'ms', stats: side}})};
}
const decide = (runs, p = plan) => benchmark.gh51CandidateDecision(p, runs);
const sideScope = {engine: scope.engine, workload: scope.workload, stage: scope.stage, cache: scope.cache};

test('GH-51 AC-18: a candidate within the side-cost cap in every run can be adopted', () => {
  assert.deepEqual(decide([run('r1'), run('r2', {n: 2, p50: 16.7, p95: 40})]).reasons, ['thresholds-met']);
});

test('GH-51 AC-18: a run whose side cost exceeds the cap rejects the candidate', () => {
  const result = decide([run('r1'), run('r2', {n: 2, p50: 16.701, p95: 17})]);
  assert.equal(result.decision, 'reject');
  assert.deepEqual(result.reasons, ['side-cost-exceeded']);
  const p95 = {...plan, comparison: {...plan.comparison, sideCost: {...sideCost, statistic: 'p95'}}};
  assert.deepEqual(decide([run('r1'), run('r2', {n: 2, p50: 10, p95: 17})], p95).reasons, ['side-cost-exceeded']);
  // An exceeded cap is a rejection even when other evidence is missing.
  assert.equal(decide([run('r1', {n: 2, p50: 20, p95: 20})]).decision, 'reject');
});

test('GH-51 AC-18: a run without a usable side-cost measurement defers the candidate', () => {
  for (const runs of [
    [run('r1'), run('r2', 'absent')],
    [run('r1'), run('r2', null)],
    [run('r1'), run('r2', {n: 1, p50: 10, p95: 10})],
    [run('r1'), run('r2', {n: 0, p50: null, p95: null})],
  ]) {
    const result = decide(runs);
    assert.equal(result.decision, 'defer');
    assert.deepEqual(result.reasons, ['side-cost-unmeasured']);
  }
});

test('GH-51 AC-18: a side-cost measurement must match the registered cap and run', () => {
  const other = run('r2');
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, runId: 'r1'}}]), /side cost/i);
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, group: 'off'}}]), /side cost/i);
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, metric: 'read-ms'}}]), /side cost/i);
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, unit: 's'}}]), /side cost/i);
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, stats: {n: 2, p50: 12, p95: 10}}}]), /side cost/i);
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, stats: {n: 2, p50: Number.NaN, p95: 10}}}]), /side cost/i);
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, stats: {n: 1.5, p50: 1, p95: 1}}}]), /side cost/i);
  // No values but a statistic, another plan, another series, or more values than the run's attempts.
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, stats: {n: 0, p50: 5, p95: null}}}]), /side cost/i);
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, planId: 'b'.repeat(64)}}]), /side cost/i);
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, scope: {...sideScope, cache: 'cold'}}}]), /side cost/i);
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, scope: {...sideScope, workload: 'hud'}}}]), /side cost/i);
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, scope: {...sideScope, metric: 'frame-ms'}}}]), /side cost/i);
  assert.throws(() => decide([run('r1'), {...other, sideCost: {...other.sideCost, stats: {n: 3, p50: 1, p95: 1}}}]), /side cost/i);
  // Without a registered cap a run must not carry a side-cost measurement, and runs without one decide as before.
  const uncapped = {...plan, comparison: {...plan.comparison, sideCost: undefined}};
  delete uncapped.comparison.sideCost;
  assert.throws(() => decide([run('r1'), run('r2')], uncapped), /side cost/i);
  assert.equal(decide([run('r1', 'absent'), run('r2', 'absent')], uncapped).decision, 'adopt');
  // A cap stated as not applicable (the candidate has no input) is no cap.
  const notApplicable = {...plan, comparison: {...plan.comparison, sideCost: {status: 'not-applicable', reason: 'the candidate reads no input'}}};
  assert.equal(decide([run('r1', 'absent'), run('r2', 'absent')], notApplicable).decision, 'adopt');
  assert.throws(() => decide([run('r1'), run('r2')], notApplicable), /side cost/i);
});

test('GH-51 AC-18: the registered side-cost cap names the candidate group, a statistic and a finite cap', () => {
  const comparison = plan.comparison;
  for (const bad of [
    {...sideCost, group: 'off'}, {...sideCost, group: 'other'}, {...sideCost, statistic: 'p99'}, {...sideCost, cap: -1},
    {...sideCost, cap: Number.POSITIVE_INFINITY}, {...sideCost, metric: ' '}, {...sideCost, unit: ''}, {...sideCost, extra: 1}, null,
    {...sideCost, method: undefined}, {...sideCost, method: ' '}, {status: 'not-applicable'}, {status: 'not-applicable', reason: ' '},
    {status: 'not-applicable', reason: 'x', cap: 1}, {status: 'other', reason: 'x'}, {...sideCost, cache: ' '},
  ]) assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, sideCost: bad}), /side cost/i);
  assert.doesNotThrow(() => benchmark.verifyGh51Thresholds(comparison));
  // A side-cost metric may not share a judged metric's name.
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, sideCost: {...sideCost, metric: 'prepare-ms'}}), /side cost/i);
});

test('GH-51 AC-18: a side cost registered for another series is judged on that series', () => {
  const coldScope = {...sideScope, cache: 'cold'};
  const coldSeries = {cache: 'cold', validTarget: 3, maxAttempts: 4};
  const crossPlan = {...plan, comparison: {...plan.comparison, sideCost: {...sideCost, cache: 'cold'}}, sideCostSeries: coldSeries};
  const coldRun = (runId, stats = {n: 3, p50: 10, p95: 12}) => ({...run(runId), sideCost: {...run(runId).sideCost, scope: coldScope, stats}});
  assert.deepEqual(decide([coldRun('r1'), coldRun('r2')], crossPlan).reasons, ['thresholds-met']);
  assert.deepEqual(decide([coldRun('r1'), coldRun('r2', {n: 3, p50: 20, p95: 20})], crossPlan).reasons, ['side-cost-exceeded']);
  // The valid target and the bound on n are those of the side-cost series, not of the judged series (2 attempts here).
  assert.deepEqual(decide([coldRun('r1'), coldRun('r2', {n: 2, p50: 10, p95: 10})], crossPlan).reasons, ['side-cost-unmeasured']);
  assert.deepEqual(decide([coldRun('r1'), coldRun('r2', {n: 4, p50: 10, p95: 10})], crossPlan).reasons, ['thresholds-met']);
  assert.throws(() => decide([coldRun('r1'), coldRun('r2', {n: 5, p50: 10, p95: 10})], crossPlan), /side cost/i);
  // A summary of the judged series is not one of the registered series.
  assert.throws(() => decide([run('r1'), run('r2')], crossPlan), /side cost/i);
  // The decision takes the side-cost series from the plan, and only when the cap names another series.
  const withSeries = series => { const p = {...crossPlan, sideCostSeries: series}; if (series === undefined) delete p.sideCostSeries; return p; };
  for (const series of [undefined, null, {...coldSeries, cache: 'warm'}, {...coldSeries, validTarget: 0}, {...coldSeries, maxAttempts: 2}, {...coldSeries, extra: 1}]) {
    assert.throws(() => decide([coldRun('r1'), coldRun('r2')], withSeries(series)), /side cost series/i, JSON.stringify(series));
  }
  assert.throws(() => decide([run('r1'), run('r2')], {...plan, sideCostSeries: coldSeries}), /side cost series/i);
  // A cap that names the judged series is judged as before.
  assert.deepEqual(decide([run('r1'), run('r2')], {...plan, comparison: {...plan.comparison, sideCost: {...sideCost, cache: 'warm'}}}).reasons, ['thresholds-met']);
});

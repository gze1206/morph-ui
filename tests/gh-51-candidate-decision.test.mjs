import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import * as benchmark from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-18: candidate needs every independent run to meet gain and guardrail', () => {
  const groups = ['off', 'on'];
  const scope = {engine: 'memory', workload: 'hud', stage: 'state', cache: 'warm', metric: 'update-cpu-ms', unit: 'ms'};
  const primary = {workload: 'hud', metric: 'update-cpu-ms', unit: 'ms', direction: 'lower-is-better', denominator: 'none',
    thresholdUnit: 'ms', noise: {value: 1, unit: 'ms', method: 'pilot'}, minimumGain: 2, maxRegression: 5};
  const guard = {metric: 'allocated-bytes', unit: 'bytes', direction: 'lower-is-better', denominator: 'none',
    thresholdUnit: 'bytes', noise: {value: 1, unit: 'bytes', method: 'pilot'}, maxRegression: 10, statistic: 'p95'};
  const target = {tfm: 'net11.0', hostRuntime: '.NET 11.0.1'};
  const plan = {planId: 'a'.repeat(64), groups, scope, target, affectedTargets: [target], validTarget: 2, requiredRuns: 2,
    comparison: {kind: 'code', baseline: 'off', candidate: 'on', primary, guardrails: [guard]}};
  function summary(runId, metric, unit, direction, values) {
    const metricScope = {...scope, metric, unit};
    const rows = [];
    for (let block = 0; block < 2; block++) {
      const order = benchmark.gh51BlockOrder(groups, block);
      for (const [position, group] of order.entries()) rows.push({...metricScope, group, block, position, order,
        status: 'ok', value: values[group]});
    }
    return benchmark.gh51PairedSummary({planId: plan.planId, runId},
      {groups, baseline: 'off', candidate: 'on', direction, attempts: 2, scope: metricScope}, rows);
  }
  function run(runId, candidateTime = 6, candidateBytes = 105) {
    return {conformant: true, target, evidence: [{ref: 'docs/benchmarks/gh-51/' + runId + '.jsonl', sha256: createHash('sha256').update(runId).digest('hex')}],
      primary: summary(runId, primary.metric, primary.unit, primary.direction, {off: 10, on: candidateTime}),
      guards: {'allocated-bytes': summary(runId, guard.metric, guard.unit, 'higher-is-better', {off: 100, on: candidateBytes})}};
  }
  const accepted = benchmark.gh51CandidateDecision(plan, [run('r1'), run('r2')]);
  assert.equal(accepted.decision, 'adopt');
  assert.equal(accepted.provisional, true);
  assert.deepEqual(accepted.target, target);
  assert.deepEqual(accepted.measuredTargets, [target]);
  assert.deepEqual(accepted.unmeasuredTargets, []);
  assert.deepEqual(accepted.evidence, [
    {runId: 'r1', files: run('r1').evidence}, {runId: 'r2', files: run('r2').evidence},
  ]);
  assert.equal(benchmark.gh51CandidateDecision(plan, [run('r1'), run('r2', 9)]).decision, 'defer');
  assert.equal(benchmark.gh51CandidateDecision(plan, [run('r1'), run('r2', 1000)]).decision, 'reject');
  assert.equal(benchmark.gh51CandidateDecision(plan, [run('r1'), run('r2', 15)]).decision, 'defer');
  assert.equal(benchmark.gh51CandidateDecision(plan, [run('r1'), run('r2', 8)]).decision, 'defer');
  assert.equal(benchmark.gh51CandidateDecision({...plan, validTarget: 3}, [run('r1'), run('r2')]).decision, 'defer');
  assert.equal(benchmark.gh51CandidateDecision(plan, [run('r1'), run('r2', 6, 120)]).decision, 'reject');
  assert.equal(benchmark.gh51CandidateDecision(plan, [run('r1'), run('r2', 6, 110)]).decision, 'adopt');
  assert.equal(benchmark.gh51CandidateDecision(plan, [run('r1')]).decision, 'defer');
  assert.equal(benchmark.gh51CandidateDecision(plan, [{...run('r1'), conformant: null}, run('r2')]).decision, 'defer');
  assert.equal(benchmark.gh51CandidateDecision(plan, [{...run('r1'), conformant: false}, run('r2')]).decision, 'reject');
  const multiple = benchmark.gh51CandidateDecision(plan, [run('r1'), {...run('r2', 1000, 120), conformant: false}]);
  assert.deepEqual(multiple.reasons, ['conformance-failed', 'primary-regression', 'guardrail-exceeded']);
  assert.throws(() => benchmark.gh51CandidateDecision(plan, [run('r1'), run('r1')]), /run/i);
  assert.throws(() => benchmark.gh51CandidateDecision(plan, [run('r1'), {...run('r2'), target: {...target, tfm: 'netstandard2.1'}}]), /target/i);
  assert.throws(() => benchmark.gh51CandidateDecision({...plan, target: undefined}, [run('r1')]), /target/i);
  assert.throws(() => benchmark.gh51CandidateDecision(plan, [run('r1'), {...run('r2'), evidence: []}]), /evidence/i);
  assert.throws(() => benchmark.gh51CandidateDecision(plan, [run('r1'), {...run('r2'), evidence: [{ref: '../other', sha256: 'c'.repeat(64)}]}]), /evidence/i);
  assert.throws(() => benchmark.gh51CandidateDecision(plan, [run('r1'), {...run('r2'), evidence: run('r1').evidence}]), /evidence/i);
  const otherTarget = {tfm: 'netstandard2.1', hostRuntime: '.NET 11.0.1'};
  const partial = benchmark.gh51CandidateDecision({...plan, affectedTargets: [target, otherTarget]}, [run('r1'), run('r2')]);
  assert.equal(partial.decision, 'defer');
  assert.deepEqual(partial.unmeasuredTargets, [{...otherTarget, decision: 'not-adopted'}]);
  assert.ok(partial.reasons.includes('unmeasured-targets'));
  const none = benchmark.gh51CandidateDecision(plan, []);
  assert.deepEqual(none.measuredTargets, []);
  assert.deepEqual(none.unmeasuredTargets, [{...target, decision: 'not-adopted'}]);
  assert.throws(() => benchmark.gh51CandidateDecision({...plan, affectedTargets: []}, [run('r1')]), /target/i);
  assert.throws(() => benchmark.gh51CandidateDecision({...plan, affectedTargets: [otherTarget]}, [run('r1')]), /target/i);
  assert.throws(() => benchmark.gh51CandidateDecision(plan, [{...run('r1'), target: {...target, renderer: 'other'}}]), /target/i);
  const first = run('r1');
  const second = run('r2');
  assert.throws(() => benchmark.gh51CandidateDecision(plan, [first, {...second, evidence: [{...second.evidence[0], sha256: first.evidence[0].sha256}]}]), /evidence/i);
  assert.throws(() => benchmark.gh51CandidateDecision(plan, [
    {...first, evidence: [{ref: 'https://example.com/a', sha256: first.evidence[0].sha256}]},
    {...second, evidence: [{ref: 'https://EXAMPLE.com/a#part', sha256: second.evidence[0].sha256}]},
  ]), /evidence/i);
  assert.throws(() => benchmark.gh51CandidateDecision(plan, [
    {...first, evidence: [{ref: 'https://example.com/a?v=1', sha256: first.evidence[0].sha256}]},
    {...second, evidence: [{ref: 'https://example.com/a?v=2', sha256: second.evidence[0].sha256}]},
  ]), /evidence/i);
  assert.throws(() => benchmark.gh51CandidateDecision(plan, [{...run('r1'), evidence: [{ref: 'https://user:pass@example.com/raw', sha256: 'c'.repeat(64)}]}]), /evidence/i);
  const split = {...run('r1'), evidence: [...run('r1').evidence, {ref: 'https://example.com/immutable/raw-2', sha256: 'd'.repeat(64)}]};
  assert.equal(benchmark.gh51CandidateDecision(plan, [split, run('r2')]).evidence[0].files.length, 2);
  assert.throws(() => benchmark.gh51CandidateDecision(plan, [run('r1'), {...run('r2'), guards: {}}]), /guard/i);
  const relative = {...primary, denominator: 'baseline', zeroDenominator: 'defer', thresholdUnit: '%', noise: {...primary.noise, unit: '%'}};
  assert.deepEqual(benchmark.gh51CandidateDecision({...plan, comparison: {...plan.comparison, primary: relative}}, [run('r1'), run('r2')]).reasons, ['relative-thresholds-not-supported']);
  const contract = {...plan.comparison, kind: 'contract', stage: 'create', primary: {...primary, statistic: 'p50'}};
  assert.deepEqual(benchmark.gh51CandidateDecision({...plan, comparison: contract}, [run('r1'), run('r2')]).reasons, ['contract-comparison-not-supported']);
});

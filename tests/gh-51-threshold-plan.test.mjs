import test from 'node:test';
import assert from 'node:assert/strict';
import * as benchmark from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-11: comparison thresholds require units, direction, denominator and noise method', () => {
  const primary = {workload: 'hud', metric: 'update-cpu-ms', unit: 'ms', direction: 'lower-is-better',
    denominator: 'baseline', zeroDenominator: 'defer', thresholdUnit: '%', noise: {value: 1, unit: '%', method: 'pilot repeated baseline'}, minimumGain: 3, maxRegression: 2};
  const guard = {metric: 'allocated-bytes', unit: 'bytes', direction: 'lower-is-better',
    denominator: 'none', thresholdUnit: 'bytes', noise: {value: 8, unit: 'bytes', method: 'counter resolution'}, maxRegression: 64, statistic: 'p95'};
  const comparison = {kind: 'pass', baseline: 'off', candidate: 'on', primary, guardrails: [guard]};
  assert.doesNotThrow(() => benchmark.verifyGh51Thresholds(comparison));
  const {maxRegression, ...withoutRegression} = primary;
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, primary: withoutRegression}), /regression/i);
  assert.doesNotThrow(() => benchmark.verifyGh51Thresholds({...comparison, kind: 'contract', stage: 'create', primary: {...primary, maxRegression: 2, statistic: 'p50'}}));
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, kind: 'contract', stage: 'create', primary: withoutRegression}), /regression/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, kind: 'contract', stage: 'create', primary: {...primary, maxRegression: -1, statistic: 'p50'}}), /regression/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, kind: 'contract', stage: 'create', primary: {...primary, maxRegression: 2}}), /statistic/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, kind: 'contract', stage: 'create', primary: {...primary, maxRegression: 2, statistic: 'p95'}}), /statistic/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, kind: 'contract'}), /stage/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, primary: {...primary, noise: {value: 1, unit: '%', method: ''}}}), /noise/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, primary: {...primary, noise: {...primary.noise, unit: 'ms'}}}), /noise/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, primary: {...primary, noise: {...primary.noise, value: -1}}}), /noise/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, primary: {...primary, denominator: 'none'}}), /unit/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, primary: {...primary, minimumGain: NaN}}), /gain/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, baseline: 'on'}), /comparison/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, primary: {...primary, direction: 'unknown'}}), /direction/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, primary: {...primary, zeroDenominator: 'ignore'}}), /denominator/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, guardrails: [{...guard, maxRegression: -1}]}), /regression/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, guardrails: [{...guard, statistic: 'unknown'}]}), /statistic/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, guardrails: [guard, guard]}), /duplicate/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, guardrails: [{...guard, workload: 'other'}]}), /workload/i);
  assert.throws(() => benchmark.verifyGh51Thresholds({...comparison, guardrails: []}), /guardrail/i);
});

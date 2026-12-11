import test from 'node:test';
import assert from 'node:assert/strict';
import * as benchmark from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-15: block order alternates or cycles all permutations', () => {
  assert.deepEqual(benchmark.gh51BlockOrder(['a', 'b'], 0), ['a', 'b']);
  assert.deepEqual(benchmark.gh51BlockOrder(['a', 'b'], 1), ['b', 'a']);
  assert.deepEqual(benchmark.gh51BlockOrder(['a', 'b'], 2), ['a', 'b']);
  const orders = Array.from({length: 6}, (_, i) => benchmark.gh51BlockOrder(['a', 'b', 'c'], i));
  assert.equal(new Set(orders.map(order => order.join(','))).size, 6);
  assert.deepEqual(benchmark.gh51BlockOrder(['a', 'b', 'c'], 6), orders[0]);
  assert.throws(() => benchmark.gh51BlockOrder(['a', 'a'], 0), /groups/i);
  assert.throws(() => benchmark.gh51BlockOrder(['a', 'b'], -1), /block/i);
  assert.throws(() => benchmark.gh51BlockOrder(['a'], 0), /groups/i);
  assert.throws(() => benchmark.gh51BlockOrder(['a', 'b'], 1.5), /block/i);
});

test('GH-51 AC-13: stop on valid target or defer at maximum attempts', () => {
  const plan = {validTarget: 2, maxAttempts: 3};
  assert.equal(benchmark.gh51BlockProgress(plan, []), 'continue');
  assert.equal(benchmark.gh51BlockProgress(plan, [true, false]), 'continue');
  assert.equal(benchmark.gh51BlockProgress(plan, [true, false, true]), 'complete');
  assert.equal(benchmark.gh51BlockProgress(plan, [false, false, true]), 'defer');
  assert.throws(() => benchmark.gh51BlockProgress(plan, [true, true, false]), /after stop/i);
  assert.throws(() => benchmark.gh51BlockProgress(plan, [true, {value: 7}]), /validity/i);
  assert.throws(() => benchmark.gh51BlockProgress({validTarget: 4, maxAttempts: 3}, []), /plan/i);
  assert.throws(() => benchmark.gh51BlockProgress(plan, [false, false, false, true]), /after stop/i);
});

test('GH-51 AC-15: next order counts every attempted block, including invalid ones', () => {
  const groups = ['a', 'b'];
  const plan = {validTarget: 2, maxAttempts: 4};
  assert.deepEqual(benchmark.gh51NextBlockOrder(groups, plan, []), ['a', 'b']);
  assert.deepEqual(benchmark.gh51NextBlockOrder(groups, plan, [false]), ['b', 'a']);
  assert.deepEqual(benchmark.gh51NextBlockOrder(groups, plan, [false, true]), ['a', 'b']);
  assert.throws(() => benchmark.gh51NextBlockOrder(groups, plan, [true, true]), /after stop/i);
  assert.throws(() => benchmark.gh51BlockOrder([' a', 'a'], 0), /groups/i);
  assert.throws(() => benchmark.gh51BlockOrder(['a', 'b', 'c', 'd'], 0), /groups/i);
  assert.throws(() => benchmark.gh51BlockProgress({validTarget: 0, maxAttempts: 1}, []), /plan/i);
  assert.throws(() => benchmark.gh51BlockProgress({validTarget: 1, maxAttempts: 2.5}, []), /plan/i);
});

import test from 'node:test';
import assert from 'node:assert/strict';
import * as benchmark from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-17: paired summary excludes incomplete blocks and reports nearest-rank percentiles', () => {
  const header = {planId: 'a'.repeat(64), runId: 'run-1'};
  const groups = ['off', 'on', 'manual'];
  const config = {groups, baseline: 'off', candidate: 'on', direction: 'lower-is-better', attempts: 3,
    scope: {engine: 'test', workload: 'hud', stage: 'state-1', cache: 'warm', metric: 'update-cpu-ms', unit: 'ms'}};
  const rows = [];
  for (let block = 0; block < 3; block++) {
    const order = benchmark.gh51BlockOrder(groups, block);
    for (const [position, group] of order.entries()) {
      const values = {off: [10, 11, 8], on: [7, 9, 6], manual: [5, 5, 4]};
      rows.push({engine: 'test', workload: 'hud', stage: 'state-1', group, block, position, order,
        cache: 'warm', metric: 'update-cpu-ms', unit: 'ms', status: 'ok', value: values[group][block]});
    }
  }
  rows.splice(rows.findIndex(row => row.block === 1 && row.group === 'manual'), 1);
  const result = benchmark.gh51PairedSummary(header, config, rows);
  assert.deepEqual(result.excludedBlocks, [1]);
  assert.equal(result.excludedCount, 1);
  assert.deepEqual(result.exclusionReasons, [{block: 1, group: 'manual', status: 'missing', reason: 'no sample recorded'}]);
  assert.equal(result.missingnessBias, 'possible');
  assert.deepEqual(result.groups.off, {n: 2, p50: 8, p95: 10});
  assert.deepEqual(result.groups.on, {n: 2, p50: 6, p95: 7});
  assert.deepEqual(result.difference, {n: 2, p50: 2, p95: 3});
  assert.equal(result.runId, 'run-1');
  assert.equal(result.baseline, 'off');
  assert.equal(result.candidate, 'on');
  const reversed = benchmark.gh51PairedSummary(header, {...config, direction: 'higher-is-better'}, rows);
  assert.deepEqual(reversed.difference, {n: 2, p50: -3, p95: -2});
  const failed = rows.map(row => row.block === 2 && row.group === 'manual'
    ? {...row, status: 'failed', value: null, reason: 'engine failed'} : row);
  const failedResult = benchmark.gh51PairedSummary(header, config, failed);
  assert.deepEqual(failedResult.excludedBlocks, [1, 2]);
  assert.deepEqual(failedResult.exclusionReasons[1], {block: 2, group: 'manual', status: 'failed', reason: 'engine failed'});
  const empty = benchmark.gh51PairedSummary(header, config, []);
  assert.deepEqual(empty.excludedBlocks, [0, 1, 2]);
  assert.deepEqual(empty.difference, {n: 0, p50: null, p95: null});
  assert.throws(() => benchmark.gh51PairedSummary(header, config, [...rows, {...rows[0]}]), /duplicate/i);
  assert.throws(() => benchmark.gh51PairedSummary(header, config, [...rows, {...rows[0], workload: 'other', block: 1}]), /scope/i);
  assert.throws(() => benchmark.gh51PairedSummary(header, {...config, direction: 'unknown'}, rows), /direction/i);
  assert.throws(() => benchmark.gh51PairedSummary(header, config, [{...rows[0], order: [...rows[0].order].reverse()}]), /order/i);
  assert.throws(() => benchmark.gh51PairedSummary(header, config, [{...rows[0], value: NaN}]), /value/i);
  assert.throws(() => benchmark.gh51PairedSummary(header, config, [{...rows[0], runId: 'other'}]), /fields/i);
  assert.throws(() => benchmark.gh51PairedSummary(header, config, [{...rows[0], block: 3}]), /block/i);
  assert.throws(() => benchmark.gh51PairedSummary(header, {...config, candidate: 'off'}, rows), /groups/i);
  const excluded = rows.map(row => row.block === 2 && row.group === 'manual'
    ? {...row, status: 'excluded', reason: 'predeclared'} : row);
  assert.equal(benchmark.gh51PairedSummary(header, config, excluded).exclusionReasons[1].status, 'excluded');
  const pair = ['off', 'on'];
  const pairConfig = {...config, groups: pair, attempts: 1};
  const pairRows = pair.map((group, position) => ({...rows[0], group, block: 0, order: pair, position, value: position ? 7 : 10}));
  const pairResult = benchmark.gh51PairedSummary(header, pairConfig, pairRows);
  assert.equal(pairResult.excludedCount, 0);
  assert.equal(pairResult.missingnessBias, 'not-assessed');
});

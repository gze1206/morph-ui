import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {gh51BlockOrder, gh51BlockProgress} from '../tools/phase2-benchmark.mjs';
test('GH-164 formal runner pure state', () => {
  const result = spawnSync('dotnet', ['fsi', 'tests/formal-runner-state.test.fsx'], {encoding:'utf8', timeout:60000});
  assert.equal(result.status, 0, result.stdout + result.stderr);
  const actual = JSON.parse(result.stdout.split('REFERENCE:')[1]);
  const groups = ['b','a','c'];
  assert.deepEqual(actual.orders, Array.from({length:12}, (_, i) => gh51BlockOrder(groups, i)));
  assert.deepEqual(actual.progress, [[],[true],[false,true],[true,true],[false,false,false,false]].map(values => gh51BlockProgress({validTarget:2,maxAttempts:4}, values))); 
});

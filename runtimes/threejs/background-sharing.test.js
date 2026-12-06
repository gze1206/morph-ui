import test from 'node:test';
import assert from 'node:assert/strict';
import * as bindings from './bindings.js';

test('GH-29 AC-1: immutable colors share only identical values within a pool', () => {
  assert.equal(typeof bindings.createBackgroundPool, 'function');
  const pool = bindings.createBackgroundPool();
  const a = pool('#12345680');
  assert.strictEqual(a, pool('#12345680'));
  assert.notStrictEqual(a, pool('#123456ff'));
  assert.notStrictEqual(a, pool('#65432180'));
  assert.ok(Object.isFrozen(a));
  assert.notStrictEqual(a, bindings.createBackgroundPool()('#12345680'));
});

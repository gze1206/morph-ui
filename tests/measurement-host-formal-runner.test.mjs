import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
test('GH-164 formal runner pure state', () => {
  const result = spawnSync('dotnet', ['fsi', 'tests/formal-runner-state.test.fsx'], {encoding:'utf8', timeout:60000});
  assert.equal(result.status, 0, result.stdout + result.stderr);
});

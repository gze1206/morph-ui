import test from 'node:test';
import assert from 'node:assert/strict';
import {execFileSync} from 'node:child_process';

test('GH-51 AC-1: compiler probe records measured intervals and matching inventory output', () => {
  const output = execFileSync('dotnet', ['run', '--project', 'benchmarks/backend-probe/backend-probe.fsproj', '-c', 'Release', '--', '--compiler-probe'], {encoding: 'utf8'});
  const result = JSON.parse(output.trim().split(/\r?\n/).at(-1));
  assert.equal(result.fixture, 'inventory-24');
  assert.equal(result.matchesFixture, true);
  assert.equal(result.overlapping, true);
  assert.deepEqual(result.intervals.map(x => x.stage), ['normalize', 'layout', 'lower', 'serialize', 'total']);
  for (const sample of result.intervals) {
    assert.ok(Number.isFinite(sample.elapsedTicks) && sample.elapsedTicks >= 0);
    assert.ok(Number.isSafeInteger(sample.allocatedBytes) && sample.allocatedBytes >= 0);
  }
  assert.ok(result.outputBytes > 0);
});

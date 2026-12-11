import test from 'node:test';
import assert from 'node:assert/strict';
import {execFileSync} from 'node:child_process';

test('GH-51 AC-1: compiler probe records measured intervals and matching inventory output', () => {
  const output = execFileSync('dotnet', ['run', '--project', 'benchmarks/backend-probe/backend-probe.fsproj', '-c', 'Release', '--', '--compiler-probe'], {encoding: 'utf8', timeout: 120000});
  const result = JSON.parse(output.trim().split(/\r?\n/).at(-1));
  assert.equal(result.fixture, 'inventory-24');
  assert.equal(result.matchesFixture, true);
  assert.equal(result.overlapping, true);
  assert.deepEqual(result.intervals.map(x => x.stage), ['normalize', 'layout', 'lower', 'serialize', 'total']);
  assert.ok(result.intervals.find(x => x.stage === 'serialize').allocatedBytes > 0);
  assert.ok(result.intervals.find(x => x.stage === 'total').allocatedBytes > 0);
});

test('GH-51 AC-1: compiler collector records repeated fixture samples and output artifacts', () => {
  const output = execFileSync('dotnet', ['run', '--project', 'benchmarks/backend-probe/backend-probe.fsproj', '-c', 'Release', '--', '--compiler-measure', 'inventory-100', '1', '2'], {encoding: 'utf8', timeout: 120000});
  const result = JSON.parse(output.trim().split(/\r?\n/).at(-1));
  assert.equal(result.fixture, 'inventory-100');
  assert.equal(result.matchesFixture, true);
  assert.equal(result.warmupCount, 1);
  assert.equal(result.configuration, 'Release');
  assert.equal(result.coreTargetFramework, '.NETCoreApp,Version=v11.0');
  assert.match(result.runtimeVersion, /^\.NET /);
  assert.equal(typeof result.debuggerAttached, 'boolean');
  assert.equal(result.samples.length, 2);
  assert.ok(result.stopwatchFrequency > 0);
  for (const sample of result.samples) {
    assert.equal(sample.series, 'warm');
    assert.deepEqual(sample.intervals.map(x => x.stage), ['normalize', 'layout', 'lower', 'serialize', 'total']);
    assert.equal(sample.intervals.every(x => Number.isInteger(x.elapsedTicks) && Number.isInteger(x.allocatedBytes)), true);
    assert.match(sample.outputSha256, /^[a-f0-9]{64}$/);
    assert.ok(sample.outputBytes > 0);
  }
  assert.equal(result.samples[0].outputSha256, result.samples[1].outputSha256);
  assert.equal(result.externalProcessesIncluded, false);
  assert.equal(result.assetConversionIncluded, false);
  assert.equal(result.bundleBytes, null);
});

test('GH-51 AC-1: no warmup marks only the initial sample cold', () => {
  const output = execFileSync('dotnet', ['run', '--project', 'benchmarks/backend-probe/backend-probe.fsproj', '-c', 'Release', '--', '--compiler-measure', 'inventory-24', '0', '2'], {encoding: 'utf8', timeout: 120000});
  const result = JSON.parse(output.trim().split(/\r?\n/).at(-1));
  assert.deepEqual(result.samples.map(x => x.series), ['cold', 'warm']);
  assert.deepEqual(result.samples.map(x => x.index), [0, 1]);
});

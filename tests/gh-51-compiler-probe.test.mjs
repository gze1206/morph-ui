import test from 'node:test';
import assert from 'node:assert/strict';
import {execFileSync, spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {mkdtempSync, readFileSync, rmSync, statSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';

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
  assert.equal(result.staticBundleBytes, null);
  assert.equal('bundleBytes' in result, false);
});

test('GH-51 AC-1: no warmup marks only the initial sample cold', () => {
  const output = execFileSync('dotnet', ['run', '--project', 'benchmarks/backend-probe/backend-probe.fsproj', '-c', 'Release', '--', '--compiler-measure', 'inventory-24', '0', '2'], {encoding: 'utf8', timeout: 120000});
  const result = JSON.parse(output.trim().split(/\r?\n/).at(-1));
  assert.deepEqual(result.samples.map(x => x.series), ['cold', 'warm']);
  assert.deepEqual(result.samples.map(x => x.index), [0, 1]);
});

test('GH-51 AC-1: compiler collector writes the UIL file and records file and bundle sizes', () => {
  const parent = mkdtempSync(join(tmpdir(), 'gh51-compiler-'));
  const dir = join(parent, 'out');
  try {
  const output = execFileSync('dotnet', ['run', '--project', 'benchmarks/backend-probe/backend-probe.fsproj', '-c', 'Release', '--', '--compiler-measure', 'inventory-24', '0', '2', '--output-dir', dir], {encoding: 'utf8', timeout: 120000});
  const result = JSON.parse(output.trim().split(/\r?\n/).at(-1));
  assert.equal(result.matchesFixture, true);
  for (const sample of result.samples) {
    assert.deepEqual(sample.intervals.map(x => x.stage), ['normalize', 'layout', 'lower', 'serialize', 'total', 'write']);
    assert.equal(sample.file.path, `inventory-24-${sample.series}-${sample.index}.uil.json`);
    const bytes = readFileSync(join(dir, sample.file.path));
    assert.equal(sample.file.bytes, bytes.length);
    assert.equal(sample.file.bytes, sample.outputBytes);
    assert.equal(sample.file.sha256, createHash('sha256').update(bytes).digest('hex'));
    assert.equal(sample.file.sha256, sample.outputSha256);
  }
  assert.match(result.intermediateFiles, /^none:/);
  const roles = result.bundle.files.map(x => x.role);
  assert.equal(roles[0], 'uil');
  assert.equal(result.bundle.files[0].path, result.samples[0].file.path);
  assert.equal(result.bundle.files[0].base, 'output');
  const asset = result.bundle.files.find(x => x.path === 'games/assets/ui/panel-frame-small.png');
  assert.equal(asset.base, 'repository');
  assert.equal(asset.role, 'asset');
  assert.equal(asset.bytes, statSync('games/assets/ui/panel-frame-small.png').size);
  assert.equal(result.bundle.bytes, result.bundle.files.reduce((n, x) => n + x.bytes, 0));
  assert.equal(result.staticBundleBytes, result.bundle.bytes);
  assert.equal('bundleBytes' in result, false);
  assert.equal(result.bundle.scope, 'uil+static-style-image');
  assert.equal(result.bundle.deploymentSize, false);
  assert.deepEqual(result.bundle.excluded.map(x => x.item), ['bind.image', 'fonts', 'runtime-code', 'compression', 'engine-packaging']);
  assert.equal(result.bundle.assetBase, 'runtimes/');
  const again = spawnSync('dotnet', ['run', '--project', 'benchmarks/backend-probe/backend-probe.fsproj', '-c', 'Release', '--', '--compiler-measure', 'inventory-24', '0', '1', '--output-dir', dir], {encoding: 'utf8', timeout: 120000});
  assert.notEqual(again.status, 0);
  assert.match(again.stderr, /Output directory must be new/);
  } finally { rmSync(parent, {recursive: true, force: true}); }
});

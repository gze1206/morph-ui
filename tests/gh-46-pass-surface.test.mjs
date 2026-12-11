import test from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { resolve } from 'node:path';

test('GH-46 AC-15 preparation detects forbidden public signatures without freezing a baseline', { timeout: 720000 }, () => {
  const build = spawnSync('dotnet', ['build', 'src/Morph.Core/Morph.Core.fsproj', '-c', 'Release', '-f', 'netstandard2.1', '--disable-build-servers'], { encoding: 'utf8', timeout: 90000 });
  assert.equal(build.status, 0, `${build.stdout}\n${build.stderr}\n${build.error ?? ''}`);
  const standard = resolve('src/Morph.Core/bin/Release/netstandard2.1/Morph.Core.dll');
  const result = spawnSync('dotnet', ['run', '--project', 'tests/PassSurfaceProbe/PassSurfaceProbe.csproj', '-c', 'Release', '--disable-build-servers', '--', standard], { encoding: 'utf8', timeout: 90000, env: { ...process.env, MORPH_TEST_SKIP_SIGNATURE: '' } });
  assert.equal(result.status, 0, `${result.stdout}\n${result.stderr}\n${result.error ?? ''}`);
  assert.match(result.stdout, /Public signature canaries passed/);
  assert.match(result.stdout, /Checked \.NETCoreApp,Version=v11\.0/);
  assert.match(result.stdout, /Checked \.NETStandard,Version=v2\.1/);
  const mutations = new Map([
    ['method-parameter', 'Method parameter was not detected'],
    ['constructor-parameter', 'Constructor parameter was not detected'],
    ['base', 'Base type was not detected'],
    ['interface', 'Interface was not detected'],
    ['method-constraint', 'Method constraint was not detected'],
    ['protected', 'Protected member was not detected'],
    ['protected-internal', 'Protected internal member was not detected'],
    ['event', 'Public event name was not detected'],
  ]);
  for (const [mutation, message] of mutations) {
    const mutant = spawnSync('dotnet', ['run', '--no-build', '--project', 'tests/PassSurfaceProbe/PassSurfaceProbe.csproj', '-c', 'Release', '--', standard], { encoding: 'utf8', timeout: 60000, env: { ...process.env, MORPH_TEST_SKIP_SIGNATURE: mutation } });
    assert.notEqual(mutant.status, 0, `${mutation}: missing negative failure`);
    assert.ok(mutant.stderr.includes(message), `${mutation}: ${mutant.stdout}\n${mutant.stderr}`);
  }
});

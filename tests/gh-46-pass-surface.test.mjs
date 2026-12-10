import test from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { resolve } from 'node:path';

test('GH-46 AC-15 preparation detects forbidden public signatures without freezing a baseline', { timeout: 120000 }, () => {
  const build = spawnSync('dotnet', ['build', 'src/Morph.Core/Morph.Core.fsproj', '-c', 'Release', '-f', 'netstandard2.1', '--disable-build-servers'], { encoding: 'utf8', timeout: 50000 });
  assert.equal(build.status, 0, `${build.stdout}\n${build.stderr}\n${build.error ?? ''}`);
  const standard = resolve('src/Morph.Core/bin/Release/netstandard2.1/Morph.Core.dll');
  const result = spawnSync('dotnet', ['run', '--project', 'tests/PassSurfaceProbe/PassSurfaceProbe.csproj', '-c', 'Release', '--disable-build-servers', '--', standard], { encoding: 'utf8', timeout: 60000 });
  assert.equal(result.status, 0, `${result.stdout}\n${result.stderr}\n${result.error ?? ''}`);
  assert.match(result.stdout, /Public signature canaries passed/);
});

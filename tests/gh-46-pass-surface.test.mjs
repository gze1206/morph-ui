import test from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';

test('GH-46 AC-15 preparation detects forbidden public signatures without freezing a baseline', { timeout: 120000 }, () => {
  const result = spawnSync('dotnet', ['run', '--project', 'tests/PassSurfaceProbe/PassSurfaceProbe.csproj', '-c', 'Release', '--disable-build-servers'], { encoding: 'utf8', timeout: 110000 });
  assert.equal(result.status, 0, `${result.stdout}\n${result.stderr}\n${result.error ?? ''}`);
  assert.match(result.stdout, /Public signature canaries passed/);
});

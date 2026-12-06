import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';

test('GH-46 AC-2 AC-3 AC-4 backend behavior matches across target assemblies', () => {
  const observations = [];
  for (const target of ['net11.0', 'netstandard2.1']) {
    const run = spawnSync('dotnet', ['run', '--project', 'benchmarks/backend-probe', '-c', 'Release', `-p:CoreTarget=${target}`, '--', '--conformance'], { encoding: 'utf8', timeout: 120000 });
    assert.equal(run.status, 0, run.stderr + run.stdout);
    const result = JSON.parse(run.stdout.trim().split(/\r?\n/).at(-1));
    assert.match(result.framework, target === 'net11.0' ? /\.NETCoreApp,Version=v11\.0/ : /\.NETStandard,Version=v2\.1/);
    assert.deepEqual(result.behavior, { id: 'fixture/i0/ntarget', x: 5, event: 'open', hidden: true, staleRejected: true });
    observations.push(result.behavior);
  }
  assert.deepEqual(observations[0], observations[1]);
});

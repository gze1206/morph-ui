import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';

test('GH-46 AC-5 AC-6 AC-7 AC-8 service behavior matches both target assemblies', () => {
  const observations = [];
  for (const target of ['net11.0', 'netstandard2.1']) {
    const run = spawnSync('dotnet', ['run', '--project', 'benchmarks/backend-probe', '-c', 'Release', `-p:CoreTarget=${target}`, '--', '--services-conformance'], { encoding: 'utf8', timeout: 120000 });
    assert.equal(run.status, 0, run.stderr + run.stdout);
    const result = JSON.parse(run.stdout.trim().split(/\r?\n/).at(-1));
    assert.match(result.framework, target === 'net11.0' ? /\.NETCoreApp,Version=v11\.0/ : /\.NETStandard,Version=v2\.1/);
    assert.equal(result.behavior.textWidth, 10);
    assert.equal(result.behavior.draws, 1);
    assert.equal(result.behavior.releases, 1);
    assert.equal(result.behavior.unsupported, 'unsupported-version');
    assert.equal(result.behavior.path, 'document.uil.json');
    assert.ok(result.behavior.bytes.length > 0);
    observations.push(result.behavior);
  }
  assert.deepEqual(observations[0], observations[1]);
});

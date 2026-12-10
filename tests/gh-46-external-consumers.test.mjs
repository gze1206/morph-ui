import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { basename, dirname, join, resolve } from 'node:path';
import { spawnSync } from 'node:child_process';

test('GH-46 AC-11 independent package and F#/C# consumers build against both targets', { timeout: 300000 }, () => {
  const feed = mkdtempSync(join(tmpdir(), 'morph-ac11-'));
  assert.equal(resolve(dirname(feed)), resolve(tmpdir()));
  assert.ok(basename(feed).startsWith('morph-ac11-'));
  const version = `0.0.0-ac11-${Date.now()}-${process.pid}`;
  const options = [`-p:ContractVersion=${version}`, `-p:RestoreAdditionalProjectSources=${feed}`];
  const packages = join(feed, 'packages');
  function dotnet(args) {
    const result = spawnSync('dotnet', args, { encoding: 'utf8', timeout: 120000, env: { ...process.env, NUGET_PACKAGES: packages } });
    assert.equal(result.status, 0, `${args.join(' ')}\n${result.stdout}\n${result.stderr}\n${result.error ?? ''}`);
    return result.stdout;
  }
  try {
    dotnet(['pack', 'src/Morph.Core/Morph.Core.fsproj', '-c', 'Release', '--disable-build-servers', '-o', feed, `-p:PackageVersion=${version}`]);
    dotnet(['pack', 'tests/external-backend/ExternalBackend/ExternalBackend.csproj', '-c', 'Release', '--disable-build-servers', '-o', feed, `-p:PackageVersion=${version}`, ...options]);
    for (const name of ['CSharpConsumer/CSharpConsumer.csproj', 'FSharpConsumer/FSharpConsumer.fsproj']) {
      dotnet(['build', `tests/external-backend/${name}`, '-c', 'Release', '--disable-build-servers', ...options]);
    }
    const output = dotnet(['run', '--project', 'tests/external-backend/Smoke/Smoke.csproj', '-c', 'Release', '--disable-build-servers', ...options]);
    assert.match(output, /External C# backend and F#\/C# consumers passed\./);
    assert.match(output, /Generic conformance: memory, external render and external input passed\./);
    assert.ok(existsSync(join(packages, 'morph.core', version)));
    assert.ok(existsSync(join(packages, 'externalbackend', version)));
  } finally { rmSync(feed, { recursive: true, force: true }); }
});

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
test('GH-42 AC-4 both target assemblies produce identical UIL bytes', () => {
  const dir = mkdtempSync(join(tmpdir(), 'morph-gh42-'));
  try {
    for (const target of ['net11.0', 'netstandard2.1']) {
      const result = spawnSync('dotnet', ['run', '--project', 'tests/MultitargetFixture', `-p:CoreTarget=${target}`, '--', join(dir, target)], { encoding: 'utf8', timeout: 120000 });
      assert.equal(result.status, 0, `${target}: ${result.stderr}\n${result.stdout}`);
    }
    assert.match(readFileSync(join(dir, 'net11.0.tfm'), 'utf8'), /\.NETCoreApp,Version=v11\.0/);
    assert.match(readFileSync(join(dir, 'netstandard2.1.tfm'), 'utf8'), /\.NETStandard,Version=v2\.1/);
    assert.deepEqual(readFileSync(join(dir, 'net11.0')), readFileSync(join(dir, 'netstandard2.1')));
  } finally { rmSync(dir, { recursive: true, force: true }); }
});

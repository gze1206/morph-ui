import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { spawnSync } from 'node:child_process';

test('GH-46 AC-9 Unity editor geometry and omissions match memory baseline', { skip: !process.env.UNITY_EDITOR }, () => {
  const temp = mkdtempSync(join(tmpdir(), 'morph-gh46-unity-'));
  try {
    const memory = spawnSync('dotnet', ['run', '--project', 'benchmarks/backend-probe', '-c', 'Release', '--', '--unity-baseline'], { encoding: 'utf8', timeout: 120000 });
    assert.equal(memory.status, 0, memory.stderr + memory.stdout);
    const baseline = JSON.parse(memory.stdout.trim().split(/\r?\n/).at(-1));
    const path = join(temp, 'memory.json');
    writeFileSync(path, JSON.stringify(baseline));
    const unity = spawnSync(process.execPath, ['runtimes/unity/verify.mjs'], {
      encoding: 'utf8', timeout: 300000, env: { ...process.env, MORPH_GH46_UNITY_BASELINE: path },
    });
    assert.equal(unity.status, 0, unity.stderr + unity.stdout);
    const xml = readFileSync('runtimes/unity/TestResults.xml', 'utf8');
    assert.match(xml, /name="Gh46EditorGeometryAndOmissions"[^>]*result="Passed"/);
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
});

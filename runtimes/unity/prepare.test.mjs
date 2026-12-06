import { test } from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, rmSync } from 'node:fs';
import { spawnSync } from 'node:child_process';
import { join } from 'node:path';

// GH-32 AC-1
test('prepares shared inventory and HUD artifacts', () => {
  for (const name of ['inventory-24', 'inventory-100', 'hud']) {
    for (const suffix of ['uxml', 'uss', 'events.json', 'bindings.json', 'diagnostics.json']) {
      rmSync(join('runtimes/unity/Assets/MorphGenerated/Documents', `${name}.${suffix}`), { force: true });
    }
  }
  const run = spawnSync(process.execPath, ['runtimes/unity/verify.mjs', '--prepare'], { encoding: 'utf8', timeout: 300000 });
  assert.equal(run.status, 0, run.stderr);
  for (const name of ['inventory-24', 'inventory-100', 'hud']) {
    for (const suffix of ['uxml', 'uss', 'events.json', 'bindings.json', 'diagnostics.json']) {
      assert.ok(existsSync(join('runtimes/unity/Assets/MorphGenerated/Documents', `${name}.${suffix}`)), `${name}.${suffix} missing`);
    }
  }
});



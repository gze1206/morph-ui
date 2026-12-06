// GH-30 AC-2: graphical atlas comparison must preserve both observed frames.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, existsSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { spawnSync } from 'node:child_process';

test('GH-30 AC-2: graphical atlas test saves both frames', { timeout: 180000 }, () => {
  assert.ok(process.env.GODOT_BIN, 'GODOT_BIN is required');
  const directory = mkdtempSync(join(tmpdir(), 'morph-gh30-'));
  try {
    const result = spawnSync(process.env.GODOT_BIN, ['--path', resolve('runtimes/godot'), '--script', 'res://tests/test_inventory_atlas.gd'], {
      encoding: 'utf8', timeout: 150000, env: { ...process.env, MORPH_FRAME_DIR: directory }
    });
    assert.equal(result.status, 0, result.stderr || result.stdout);
    assert.ok(existsSync(join(directory, 'original.png')), 'original frame was not saved');
    assert.ok(existsSync(join(directory, 'atlas.png')), 'atlas frame was not saved');
  } finally { rmSync(directory, { recursive: true, force: true }); }
});

// GH-30 AC-2: the common graphical replay script must parse on Godot 4.5.1.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { resolve } from 'node:path';

test('GH-30 AC-2: common replay script parses', () => {
  assert.ok(process.env.GODOT_BIN, 'GODOT_BIN is required');
  const result = spawnSync(process.env.GODOT_BIN, ['--headless', '--path', resolve('runtimes/godot'), '--script', 'res://benchmark_phase2.gd', '--check-only'], { encoding: 'utf8', timeout: 60000 });
  assert.equal(result.status, 0, result.stderr || result.stdout);
});

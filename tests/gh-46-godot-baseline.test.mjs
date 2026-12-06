import { test } from 'node:test';
import assert from 'node:assert/strict';
import { cpSync, mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { basename, join } from 'node:path';
import { spawnSync } from 'node:child_process';

test('GH-46 AC-9 Godot and memory agree on shared clipping and visibility', { skip: !process.env.GODOT_BIN }, () => {
  const sandbox = mkdtempSync(join(tmpdir(), 'morph-gh46-godot-'));
  try {
    const project = join(sandbox, 'runtimes/godot');
    cpSync('runtimes/godot', project, { recursive: true, filter: path => basename(path) !== '.godot' });
    cpSync('tests/fixtures', join(sandbox, 'tests/fixtures'), { recursive: true });
    cpSync('games/assets', join(sandbox, 'games/assets'), { recursive: true });
    const invoke = args => spawnSync(process.env.GODOT_BIN, ['--headless', '--path', project, ...args], { encoding: 'utf8', timeout: 120000 });
    const imported = invoke(['--editor', '--import']);
    assert.equal(imported.status, 0, imported.stderr + imported.stdout);
    const godot = invoke(['--script', 'res://tests/test_gh46_baseline.gd']);
    assert.equal(godot.status, 0, godot.stderr + godot.stdout);
    const observation = godot.stdout.split(/\r?\n/).find(line => line.startsWith('GH46_OBSERVATION='));
    assert.ok(observation, godot.stdout);
    const memory = spawnSync('dotnet', ['run', '--project', 'benchmarks/backend-probe', '-c', 'Release', '--', '--engine-baseline'], { encoding: 'utf8', timeout: 120000 });
    assert.equal(memory.status, 0, memory.stderr + memory.stdout);
    const actual = JSON.parse(observation.slice('GH46_OBSERVATION='.length));
    assert.ok(actual.visible.some(Boolean), 'fixture must exercise a hit');
    assert.ok(actual.hidden.every(hit => hit === null), 'fixture must exercise visibility');
    assert.deepEqual(actual, JSON.parse(memory.stdout.trim().split(/\r?\n/).at(-1)));
  } finally {
    rmSync(sandbox, { recursive: true, force: true });
  }
});

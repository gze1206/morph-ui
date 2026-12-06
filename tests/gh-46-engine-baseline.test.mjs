import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { spawnSync } from 'node:child_process';
import * as THREE from '../runtimes/threejs/vendor/three.module.min.js';
import { buildUil } from '../runtimes/threejs/builder.js';

test('GH-46 AC-9 Three.js and memory agree on shared clipping and visibility', () => {
  const document = JSON.parse(readFileSync(new URL('./fixtures/phase2/wrappers.json', import.meta.url)));
  const oldDocument = globalThis.document;
  const ctx = { clearRect() {}, save() {}, beginPath() {}, rect() {}, clip() {}, fillText() {}, restore() {}, measureText() { return { width: 0 }; } };
  globalThis.document = { createElement: () => ({ getContext: () => ctx }) };
  const ui = buildUil(document);
  const points = [[7, 11], [16, 15], [32, 15], [34, 15], [16, 32]];
  const hits = () => points.map(([x, y]) => {
    const origin = ui.root.localToWorld(new THREE.Vector3(x, y, 5));
    return ui.pick(new THREE.Raycaster(origin, new THREE.Vector3(0, 0, -1)));
  });
  try {
    const visible = hits();
    ui.updateState({ open: false }, ['open']);
    const hidden = hits();
    const run = spawnSync('dotnet', ['run', '--project', 'benchmarks/backend-probe', '-c', 'Release', '--', '--engine-baseline'], { encoding: 'utf8', timeout: 120000 });
    assert.equal(run.status, 0, run.stderr + run.stdout);
    const memory = JSON.parse(run.stdout.trim().split(/\r?\n/).at(-1));
    assert.deepEqual(memory, { visible, hidden });
    assert.ok(visible.some(Boolean), 'fixture must exercise a hit');
    assert.ok(hidden.every(hit => hit === null), 'fixture must exercise visibility');
  } finally {
    ui.dispose();
    if (oldDocument === undefined) delete globalThis.document;
    else globalThis.document = oldDocument;
  }
});

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createPhaserBackend } from './backend.mjs';

const document = () => ({
  version: 1, name: 'phaser', viewport: { width: 100, height: 80 },
  root: { id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, children: [] },
});
function host() {
  const graphics = { destroyed: 0, destroy() { this.destroyed++; } };
  return { graphics, scene: { add: { graphics: () => graphics } } };
}

test('GH-46 AC-10 Phaser lifecycle owns graphics and preserves invalid replacement state', () => {
  const { scene, graphics } = host();
  assert.equal(createPhaserBackend({ ...document(), version: 99 }, { scene }).diagnostic.code, 'unsupported-version');
  const created = createPhaserBackend(document(), { scene, required: ['render'] });
  assert.equal(created.ok, true);
  const instance = created.instance;
  instance.setState('score', '7');
  const result = instance.replace({ ...document(), version: 99 });
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.field, 'version');
  assert.equal(instance.getState('score'), '7');
  instance.dispose();
  instance.dispose();
  assert.equal(graphics.destroyed, 1);
  assert.throws(() => instance.getState('score'), /disposed/i);
});

test('GH-46 AC-10 Phaser draws clipped backgrounds in order', () => {
  const calls = [];
  const graphics = {
    clear() { calls.push(['clear']); },
    fillStyle(color, alpha) { calls.push(['style', color, alpha]); },
    fillRect(...rect) { calls.push(['fill', ...rect]); },
    destroy() {},
  };
  const scene = { add: { graphics: () => graphics } };
  const source = document();
  source.root.layout = { x: 3, y: 4, width: 30, height: 30 };
  source.root.style = { background: '#112233', clip: true };
  source.root.children = [{ id: 'child', kind: 'panel', layout: { x: 5, y: 6, width: 40, height: 20 }, style: { background: '#ff000080' }, children: [] }];
  const created = createPhaserBackend(source, { scene, required: ['render'] });
  assert.equal(created.ok, true);
  assert.deepEqual(created.instance.render(), { ok: true });
  assert.deepEqual(calls, [
    ['clear'], ['style', 0x112233, 1], ['fill', 3, 4, 30, 30],
    ['style', 0xff0000, 128 / 255], ['fill', 8, 10, 25, 20],
  ]);
  created.instance.dispose();
});

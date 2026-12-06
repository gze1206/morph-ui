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

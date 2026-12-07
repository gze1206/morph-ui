import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createPhaserBackend } from './backend.mjs';

const document = () => ({
  version: 1, name: 'phaser', viewport: { width: 100, height: 80 },
  root: { id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, children: [] },
});
function host() {
  const graphics = { destroyed: 0, clear() {}, fillStyle() {}, fillRect() {}, destroy() { this.destroyed++; } };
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

test('GH-46 AC-10 Phaser replays shared clipped input and keyboard fixture', () => {
  const fixture = JSON.parse(readFileSync(new URL('../../tests/fixtures/phase2/wrappers.json', import.meta.url)));
  const { scene } = host();
  const result = createPhaserBackend(fixture, { scene, required: ['pointer', 'keyboard.activate'] });
  assert.equal(result.ok, true);
  const points = [[7, 11], [16, 15], [32, 15], [34, 15], [16, 32]];
  const expected = [
    { id: 'example/outer/inner/lower', event: 'lower.click' },
    { id: 'example/outer/inner/upper', event: 'upper.click' },
    { id: 'example/outer/inner/upper', event: 'upper.click' }, null, null,
  ];
  const instance = result.instance;
  assert.deepEqual(points.map(([x, y]) => instance.clickAt(x, y)), expected);
  instance.clickAt(16, 15);
  assert.deepEqual(instance.keyDown('Enter'), { ok: true, event: expected[1] });
  instance.setState('open', 'false');
  assert.deepEqual(points.map(([x, y]) => instance.clickAt(x, y)), points.map(() => null));
  instance.dispose();
});

test('GH-46 AC-10 Phaser rejects an incomplete graphics host and releases it', () => {
  let disposed = 0;
  const scene = { add: { graphics: () => ({ destroy() { disposed++; } }) } };
  const result = createPhaserBackend(document(), { scene, required: ['render'] });
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'invalid-host');
  assert.equal(result.diagnostic.field, 'scene');
  assert.equal(disposed, 1);
});

test('GH-46 AC-10 Phaser surface mode renders text and releases owned display resources', () => {
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {} };
  const surface = { width: 100, height: 80, getContext: () => context };
  let draws = 0, refreshes = 0, destroyed = 0, removals = 0;
  const texture = { refresh() { refreshes++; } };
  const image = { setOrigin() { return this; }, setCrop() { return this; }, setVisible() { return this; }, destroy() { destroyed++; } };
  const scene = { textures: { exists: () => false, addCanvas: () => texture, remove() { removals++; } }, add: { image: () => image } };
  const host = { status: () => 'ready', measure: () => ({ width: 10, height: 10 }), draw() { draws++; } };
  const source = document();
  source.root.children = [{ id: 'caption', kind: 'label', text: 'Hello', layout: { x: 5, y: 6, width: 40, height: 20 }, children: [] }];
  const created = createPhaserBackend(source, { scene, surface, textureKey: 'morph-test', text: { host, fontId: 'main' }, required: ['text'] });
  assert.equal(created.ok, true);
  assert.equal(created.instance.render().ok, true);
  assert.equal(draws, 1);
  assert.equal(refreshes, 1);
  created.instance.dispose();
  created.instance.dispose();
  assert.equal(destroyed, 1);
  assert.equal(removals, 1);
});

test('GH-46 AC-10 Phaser surface stays hidden until the first successful frame', () => {
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {} };
  const surface = { width: 100, height: 80, getContext: () => context };
  const image = { visible: true, setOrigin() { return this; }, setCrop() { return this; }, setVisible(value) { this.visible = value; return this; }, destroy() {} };
  const scene = { textures: { exists: () => false, addCanvas: () => ({ refresh() {} }), remove() {} }, add: { image: () => image } };
  let status = 'pending';
  const host = { status: () => status, measure: () => ({ width: 1, height: 1 }), draw() {} };
  const source = document();
  source.root.children = [{ id: 'caption', kind: 'label', text: 'A', layout: { x: 0, y: 0, width: 10, height: 10 }, children: [] }];
  const instance = createPhaserBackend(source, { scene, surface, textureKey: 'pending', text: { host, fontId: 'main' } }).instance;
  assert.equal(image.visible, false);
  assert.equal(instance.render().diagnostic.code, 'font-pending');
  assert.equal(image.visible, false);
  status = 'ready';
  assert.equal(instance.render().ok, true);
  assert.equal(image.visible, true);
  instance.dispose();
});

test('GH-46 AC-10 Phaser hides a surface after a failed text draw', () => {
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {} };
  const surface = { width: 100, height: 80, getContext: () => context };
  const image = { visible: true, setOrigin() { return this; }, setCrop() { return this; }, setVisible(value) { this.visible = value; return this; }, destroy() {} };
  const scene = { textures: { exists: () => false, addCanvas: () => ({ refresh() {} }), remove() {} }, add: { image: () => image } };
  let fail = false;
  const host = { status: () => 'ready', measure: () => ({ width: 1, height: 1 }), draw() { if (fail) throw new Error('draw failed'); } };
  const source = document();
  source.root.children = [{ id: 'caption', kind: 'label', text: 'A', layout: { x: 0, y: 0, width: 10, height: 10 }, children: [] }];
  const instance = createPhaserBackend(source, { scene, surface, textureKey: 'failure', text: { host, fontId: 'main' } }).instance;
  assert.equal(instance.render().ok, true);
  assert.equal(image.visible, true);
  fail = true;
  assert.equal(instance.render().diagnostic.code, 'text-draw-failed');
  assert.equal(image.visible, false);
  instance.dispose();
});

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createPhaserBackend } from './backend.mjs';

const testContext = (extra = {}) => ({ save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {}, drawImage() {}, ...extra });

const document = () => ({
  version: 1, name: 'phaser', viewport: { width: 100, height: 80 },
  root: { id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, children: [] },
});
function host() {
  const graphics = { destroyed: 0, clear() {}, fillStyle() {}, fillRect() {}, destroy() { this.destroyed++; } };
  return { graphics, scene: { add: { graphics: () => graphics } } };
}

test('GH-46 AC-17 Phaser rejects a malformed capability without coercion', () => {
  const result = createPhaserBackend(document(), { scene: host().scene, required: [Object.create(null)] });
  assert.equal(result.diagnostic.code, 'invalid-capability-name');
  assert.equal(result.diagnostic.cause, 'Invalid capability name.');
});

test('GH-46 AC-10 Phaser diagnoses throwing options and graphics disposal', () => {
  const invalid = createPhaserBackend(document(), { get scene() { throw null; } });
  assert.equal(invalid.diagnostic.code, 'invalid-host');
  assert.equal(invalid.diagnostic.field, 'scene');
  assert.equal(invalid.diagnostic.cause, 'null');
  let destroyed = 0, blocked = false, instance;
  const graphics = { clear() {}, fillStyle() {}, fillRect() {}, destroy() { destroyed++; try { instance.dispose(); } catch (error) { blocked = /reentrant/i.test(error.message); } throw null; } };
  instance = createPhaserBackend(document(), { scene: { add: { graphics: () => graphics } } }).instance;
  const result = instance.dispose();
  assert.equal(result.diagnostic.code, 'resource-release-failed');
  assert.equal(result.diagnostic.cause, 'null');
  assert.equal(blocked, true);
  assert.equal(instance.dispose(), undefined);
  assert.equal(destroyed, 1);
});

test('GH-46 AC-10 Phaser lifecycle owns graphics and preserves invalid replacement state', () => {
  const { scene, graphics } = host();
  assert.equal(createPhaserBackend({ ...document(), version: 99 }, { scene }).diagnostic.code, 'unsupported-version');
  const created = createPhaserBackend(document(), { scene, required: [{ name: 'morph.render', version: 1 }] });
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
  const created = createPhaserBackend(source, { scene, required: [{ name: 'morph.render', version: 1 }] });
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
  const result = createPhaserBackend(fixture, { scene, required: [{ name: 'morph.pointer', version: 1 }, { name: 'morph.keyboard.activate', version: 1 }] });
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
  const result = createPhaserBackend(document(), { scene, required: [{ name: 'morph.render', version: 1 }] });
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'unsupported-capability');
  assert.equal(result.diagnostic.field, 'capability');
  assert.equal(result.diagnostic.cause, 'morph.render');
  assert.equal(disposed, 1);
});

test('GH-46 AC-10 Phaser surface mode renders text and releases owned display resources', () => {
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {} };
  const surface = { width: 100, height: 80, getContext: () => context };
  let draws = 0, refreshes = 0, destroyed = 0, removals = 0;
  const texture = { refresh() { refreshes++; } };
  const image = { setOrigin() { return this; }, setCrop() { return this; }, setVisible() { return this; }, destroy() { destroyed++; } };
  const scene = { textures: { exists: () => false, addCanvas: () => texture, remove() { removals++; } }, make: { image: () => image }, add: { existing() {} } };
  const host = { status: () => 'ready', measure: () => ({ width: 10, height: 10 }), draw() { draws++; } };
  const source = document();
  source.root.children = [{ id: 'caption', kind: 'label', text: 'Hello', layout: { x: 5, y: 6, width: 40, height: 20 }, children: [] }];
  const created = createPhaserBackend(source, { scene, surface, textureKey: 'morph-test', text: { host, fontId: 'main' }, required: [{ name: 'ext.morph.text', version: 1 }] });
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
  const scene = { textures: { exists: () => false, addCanvas: () => ({ refresh() {} }), remove() {} }, make: { image: () => image }, add: { existing() {} } };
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
  const scene = { textures: { exists: () => false, addCanvas: () => ({ refresh() {} }), remove() {} }, make: { image: () => image }, add: { existing() {} } };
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

test('GH-46 AC-10 Phaser surface rejects texture collisions without touching the existing texture', () => {
  const context = testContext();
  const surface = { width: 100, height: 80, getContext: () => context };
  let added = 0, removed = 0;
  const scene = { textures: { exists: () => true, addCanvas() { added++; }, remove() { removed++; } }, make: { image() {} }, add: { existing() {} } };
  const result = createPhaserBackend(document(), { scene, surface, textureKey: 'existing' });
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'invalid-host');
  assert.equal(added, 0);
  assert.equal(removed, 0);
});

test('GH-46 AC-10 Phaser surface attempts all cleanup and reports failures once', () => {
  const context = testContext();
  const surface = { width: 100, height: 80, getContext: () => context };
  let destroyed = 0, removed = 0;
  const image = { setOrigin() {}, setCrop() {}, setVisible() {}, destroy() { destroyed++; throw null; } };
  const scene = { textures: { exists: () => false, addCanvas: () => ({ refresh() {} }), remove() { removed++; throw undefined; } }, make: { image: () => image }, add: { existing() {} } };
  const instance = createPhaserBackend(document(), { scene, surface, textureKey: 'cleanup' }).instance;
  const result = instance.dispose();
  assert.equal(result.diagnostic.code, 'resource-release-failed');
  assert.match(result.diagnostic.cause, /null/);
  assert.match(result.diagnostic.cause, /undefined/);
  instance.dispose();
  assert.equal(destroyed, 1);
  assert.equal(removed, 1);
});

test('GH-46 AC-10 Phaser surface guards refresh callbacks and rejects resized surfaces', () => {
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {} };
  const surface = { width: 100, height: 80, getContext: () => context };
  let instance, blocked = false;
  const texture = { refresh() { try { instance.dispose(); } catch (error) { blocked = /reentrant/i.test(error.message); } } };
  const image = { visible: false, setOrigin() {}, setCrop() {}, setVisible(value) { this.visible = value; }, destroy() {} };
  const scene = { textures: { exists: () => false, addCanvas: () => texture, remove() {} }, make: { image: () => image }, add: { existing() {} } };
  instance = createPhaserBackend(document(), { scene, surface, textureKey: 'guard' }).instance;
  assert.equal(instance.render().ok, true);
  assert.equal(blocked, true);
  surface.width = 50;
  assert.equal(instance.render().diagnostic.code, 'invalid-surface');
  assert.equal(image.visible, false);
  instance.dispose();
  assert.equal(surface.width, 50);
});

test('GH-46 AC-10 Phaser rejects a viewport larger than the supplied surface atomically', () => {
  const context = testContext();
  const surface = { width: 100, height: 80, getContext: () => context };
  let added = 0;
  const image = { setOrigin() {}, setCrop() {}, setVisible() {}, destroy() {} };
  const scene = { textures: { exists: () => false, addCanvas() { added++; return { refresh() {} }; }, remove() {} }, make: { image: () => image }, add: { existing() {} } };
  const tooLarge = { ...document(), viewport: { width: 200, height: 80 } };
  const invalid = createPhaserBackend(tooLarge, { scene, surface, textureKey: 'large' });
  assert.equal(invalid.ok, false);
  assert.equal(invalid.diagnostic.code, 'invalid-surface');
  assert.equal(added, 0);
  const instance = createPhaserBackend(document(), { scene, surface, textureKey: 'valid' }).instance;
  instance.setState('score', '7');
  const rejected = instance.replace(tooLarge);
  assert.equal(rejected.ok, false);
  assert.equal(rejected.diagnostic.code, 'invalid-surface');
  assert.equal(instance.document.viewport.width, 100);
  assert.equal(instance.getState('score'), '7');
  instance.dispose();
});

test('GH-46 AC-10 Phaser rolls back a failed surface setup', () => {
  const surface = { width: 100, height: 80, getContext: () => testContext() };
  let removed = 0;
  const scene = {
    textures: { exists: () => false, addCanvas: () => ({ refresh() {} }), remove() { removed++; throw undefined; } },
    make: { image() { throw null; } }, add: { existing() {} },
  };
  const result = createPhaserBackend(document(), { scene, surface, textureKey: 'rollback' });
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'invalid-host');
  assert.match(result.diagnostic.cause, /null/);
  assert.match(result.diagnostic.cause, /undefined/);
  assert.equal(removed, 1);
});

test('GH-46 AC-10 Phaser diagnoses unprintable graphics host failures', () => {
  const unprintable = Object.create(null);
  Object.defineProperty(unprintable, 'message', { get() { throw null; } });
  const scene = { add: { graphics() { throw unprintable; } } };
  const result = createPhaserBackend(document(), { scene });
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'invalid-host');
  assert.equal(result.diagnostic.cause, 'Unprintable thrown value.');
});

test('GH-46 AC-10 Phaser surface owns image leases and guards resource callbacks', () => {
  const drawn = [];
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {}, drawImage(...args) { drawn.push(args); } };
  const surface = { width: 100, height: 80, getContext: () => context };
  const image = { setOrigin() {}, setCrop() {}, setVisible() {}, destroy() {} };
  const scene = { textures: { exists: () => false, addCanvas: () => ({ refresh() {} }), remove() {} }, make: { image: () => image }, add: { existing() {} } };
  const source = document();
  source.root.children = [{ id: 'art', kind: 'panel', layout: { x: 1, y: 2, width: 20, height: 20 }, style: { image: 'sprite', imageSlice: [1, 1, 1, 1] }, children: [] }];
  const created = createPhaserBackend(source, { scene, surface, textureKey: 'image', images: true, required: [{ name: 'ext.morph.image', version: 1 }] });
  assert.equal(created.ok, true);
  const instance = created.instance;
  assert.equal(instance.render().diagnostic.code, 'resource-pending');
  const slot = instance.resourcesFor('art');
  assert.equal(instance.resourcesFor('art'), slot);
  let releases = 0, blocked = false;
  const resource = { width: 4, height: 4 };
  const lease = { resource, release() { releases++; try { instance.dispose(); } catch (error) { blocked = /reentrant/.test(error.message); } } };
  assert.equal(slot.complete(slot.begin('sprite'), { kind: 'success', lease }).kind, 'applied');
  assert.equal(instance.render().ok, true);
  assert.equal(drawn.length, 9);
  assert.equal(instance.replace(document()).ok, true);
  assert.equal(releases, 1);
  assert.equal(blocked, true);
  const pending = slot.begin('late');
  instance.dispose();
  assert.equal(slot.complete(pending, { kind: 'success', lease: { resource, release() { releases++; } } }).kind, 'ignored');
  assert.equal(releases, 2);
});

test('GH-46 AC-10 Phaser resource getters and release callbacks report unusual exceptions', () => {
  const surface = { width: 100, height: 80, getContext: () => testContext() };
  const image = { setOrigin() {}, setCrop() {}, setVisible() {}, destroy() {} };
  const scene = { textures: { exists: () => false, addCanvas: () => ({ refresh() {} }), remove() {} }, make: { image: () => image }, add: { existing() {} } };
  const instance = createPhaserBackend(document(), { scene, surface, textureKey: 'errors', images: true }).instance;
  const slot = instance.resourcesFor('art');
  const strange = Object.create(null);
  Object.defineProperty(strange, 'message', { get() { throw null; } });
  const invalid = { get kind() { throw strange; } };
  const ticket = slot.begin('image');
  assert.equal(slot.complete(ticket, invalid).diagnostic.cause, 'Unprintable thrown value.');
  let blocked = false;
  assert.equal(slot.complete(ticket, { kind: 'success', lease: { resource: {}, release() { try { instance.replace(document()); } catch (error) { blocked = /reentrant/.test(error.message); } throw null; } } }).kind, 'applied');
  const result = instance.replace(document());
  assert.equal(result.diagnostic.code, 'resource-release-failed');
  assert.match(result.diagnostic.cause, /null/);
  assert.equal(blocked, true);
  instance.dispose();
});

test('GH-46 AC-10 Phaser consistently diagnoses non-boolean image options', () => {
  const { scene } = host();
  const result = createPhaserBackend(document(), { scene, images: null });
  assert.equal(result.diagnostic.field, 'images');
});

// GH-46 AC-17: replay the language-neutral runtime capability requirements.
test('GH-46 AC-17 replays the shared versioned capability fixture', () => {
  const fixture = JSON.parse(readFileSync(new URL('../../tests/fixtures/backend-capabilities.json', import.meta.url)));
  let count = 0;
  for (const testCase of fixture) {
    if (testCase.scope !== 'runtime') continue;
    count++;
    const source = testCase.documentInvalid ? null : document();
    const image = { setOrigin() {}, setCrop() {}, setVisible() {}, destroy() {} };
    const surface = { width: 100, height: 80, getContext: () => testCase.renderAvailable === false ? {} : testContext() };
    const scene = { textures: { exists: () => false, addCanvas: () => ({ refresh() {} }), remove() {} }, make: { image: () => image }, add: { existing() {} } };
    const graphicsScene = testCase.renderAvailable === false ? { add: { graphics: () => ({ destroy() {} }) } } : host().scene;
    const paths = [{ scene: graphicsScene }, { scene, surface, textureKey: 'fixture' }];
    for (const options of paths) {
      const result = createPhaserBackend(source, { ...options, required: testCase.required });
      assert.equal(result.ok, testCase.expected === 'ok', testCase.id);
      if (result.ok) result.instance.dispose();
      else {
        assert.equal(result.diagnostic.code, testCase.expected, testCase.id);
        assert.equal(result.diagnostic.severity, testCase.severity, testCase.id);
        assert.equal(result.diagnostic.field, testCase.field, testCase.id);
        if ('cause' in testCase) assert.equal(result.diagnostic.cause, testCase.cause, testCase.id);
      }
    }
  }
  assert.ok(count >= 20, 'runtime fixture coverage must not be empty');
});

test('GH-46 AC-17 Phaser rejects requirements before creating graphics or textures', () => {
  let calls = 0;
  const required = [{ name: 'morph.render', version: 2 }];
  const scene = { add: { graphics() { calls++; } } };
  const normal = createPhaserBackend(document(), { scene, required });
  assert.equal(normal.diagnostic.code, 'unsupported-capability-version');
  const legacy = createPhaserBackend(document(), { scene, required: ['render'] });
  assert.equal(legacy.diagnostic.code, 'invalid-capability-name');
  assert.equal(calls, 0);
  const surface = { width: 100, height: 80, getContext: () => testContext() };
  const surfaceScene = { textures: { exists() { calls++; }, addCanvas() { calls++; }, remove() {} }, make: { image() {} }, add: { existing() {} } };
  const surfaceResult = createPhaserBackend(document(), { scene: surfaceScene, surface, textureKey: 'test', required });
  assert.equal(surfaceResult.diagnostic.code, 'unsupported-capability-version');
  assert.equal(calls, 0);
});

test('GH-46 AC-17 Phaser surface requires image drawing before allocating textures', () => {
  let created = 0;
  const context = testContext();
  delete context.drawImage;
  const surface = { width: 100, height: 80, getContext: () => context };
  const scene = { textures: { exists() { created++; }, addCanvas() { created++; }, remove() {} }, make: { image() {} }, add: { existing() {} } };
  const result = createPhaserBackend(document(), { scene, surface, textureKey: 'image', images: true, required: [{ name: 'ext.morph.image', version: 1 }] });
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'unsupported-capability');
  assert.equal(result.diagnostic.cause, 'ext.morph.image');
  assert.equal(created, 0);
});

test('GH-46 AC-17 Phaser snapshots requirements before host and document getters', () => {
  for (const source of ['scene', 'surface', 'document']) {
    const required = [{ name: 'morph.future', version: 1 }];
    const options = { scene: host().scene, required };
    const candidate = document();
    if (source === 'scene') Object.defineProperty(options, 'scene', { get() { required.length = 0; return host().scene; } });
    if (source === 'surface') Object.defineProperty(options, 'surface', { get() { required.length = 0; return undefined; } });
    if (source === 'document') Object.defineProperty(candidate, 'name', { enumerable: true, get() { required.length = 0; return 'phaser'; } });
    const result = createPhaserBackend(candidate, options);
    assert.equal(result.ok, false, source);
    assert.equal(result.diagnostic.code, 'unsupported-capability', source);
    assert.equal(result.diagnostic.cause, 'morph.future', source);
  }
});

test('GH-46 AC-17 Phaser snapshots individual versions before scene access', () => {
  const requirement = { name: 'morph.render', version: 2 };
  const options = { required: [requirement], get scene() { requirement.version = 1; return host().scene; } };
  const result = createPhaserBackend(document(), options);
  assert.equal(result.diagnostic.code, 'unsupported-capability-version');
  assert.equal(result.diagnostic.cause, 'morph.render@2');
});

test('GH-46 AC-17 Phaser accepts inherited capability fields and preserves failure order', () => {
  const inherited = Object.create({ name: 'morph.render', version: 1 });
  const valid = createPhaserBackend(document(), { scene: host().scene, required: [inherited] });
  assert.equal(valid.ok, true);
  valid.instance.dispose();
  let graphicsCalls = 0, contextCalls = 0;
  const scene = { add: { graphics() { graphicsCalls++; return {}; } } };
  const result = createPhaserBackend(document(), { scene, required: [{ name: 'morph.future', version: 1 }] });
  assert.equal(result.diagnostic.cause, 'morph.future');
  assert.equal(graphicsCalls, 0);
  const surface = { width: 100, height: 80, getContext() { contextCalls++; return {}; } };
  const surfaceResult = createPhaserBackend(document(), { scene, surface, textureKey: 'order', required: [{ name: 'morph.future', version: 1 }] });
  assert.equal(surfaceResult.diagnostic.cause, 'morph.future');
  assert.equal(contextCalls, 1);
});

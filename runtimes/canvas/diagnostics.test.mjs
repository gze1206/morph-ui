import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createCanvasBackend } from './backend.mjs';
import { createPhaserBackend } from '../phaser/backend.mjs';

const fixture = JSON.parse(readFileSync(new URL('../../tests/fixtures/backend-diagnostics.json', import.meta.url)));
const context = () => ({ save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {}, drawImage() {} });
const document = () => ({ version: 1, name: 'diagnostics', viewport: { width: 100, height: 80 }, root: { id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, children: [] } });
function create(kind, doc, options) {
  if (kind === 'canvas') return createCanvasBackend(doc, { context: context(), ...options });
  const image = { setOrigin() {}, setCrop() {}, setVisible() {}, destroy() {} };
  const scene = { textures: { exists: () => false, addCanvas: () => ({ refresh() {} }), remove() {} }, make: { image: () => image }, add: { existing() {} } };
  return createPhaserBackend(doc, { scene, surface: { width: 100, height: 80, getContext: context }, textureKey: 'diagnostics', ...options });
}
for (const kind of ['canvas', 'phaser']) {
  test(`GH-46 AC-16 ${kind} replays common diagnostics fixture`, () => {
    for (const scenario of fixture) {
      const emitted = [];
      const sink = scenario.sink === 'none' ? undefined : diagnostic => {
        emitted.push({ ...diagnostic });
        if (scenario.sink === 'throw' || scenario.sink === 'throw-first' || (scenario.sink === 'throw-second' && emitted.length === 2)) throw new Error('sink failed');
      };
      const doc = document();
      let measured = 0;
      const options = { diagnosticSink: sink };
      if (scenario.operation === 'create') doc.version = 99;
      if (scenario.operation === 'font-fallback') {
        doc.root.children.push({ id: 'label', kind: 'label', text: scenario.text, layout: { x: 0, y: 0, width: 20, height: 20 }, children: [] });
        options.text = { fontId: scenario.primaryId, fallbackFontId: scenario.fallbackId, host: { status: id => id === scenario.primaryId ? 'failed' : 'ready', measure() { measured++; return { width: 1, height: 1 }; }, draw() {} } };
      }
      if (scenario.operation === 'resource-fallback') options.images = true;
      const created = create(kind, doc, options);
      let outcome = created;
      if (scenario.operation === 'font-fallback') {
        assert.equal(created.ok, true, scenario.id);
        outcome = created.instance.render();
        assert.equal(measured, scenario.measured, scenario.id);
      } else if (scenario.operation === 'resource-fallback') {
        assert.equal(created.ok, true, scenario.id);
        const slot = created.instance.resourcesFor('image');
        const ticket = slot.begin(scenario.primaryId, { fallbackId: scenario.fallbackId });
        if (scenario.stale) slot.begin('new');
        outcome = slot.complete(ticket, { kind: 'failure', cause: scenario.primaryCause });
        if (outcome.kind === 'retry') assert.equal(outcome.ticket.id, scenario.fallbackId);
      }
      const code = outcome.ok === true ? 'ok' : outcome.kind === 'retry' || outcome.kind === 'ignored' ? outcome.kind : outcome.diagnostic?.code;
      assert.equal(code, scenario.expectedCode, `${kind}: ${scenario.id}`);
      if (scenario.emittedCodes) assert.deepEqual(emitted.map(value => value.code), scenario.emittedCodes, scenario.id);
      else assert.equal(emitted.length, scenario.emitted, scenario.id);
      if (created.ok) created.instance.dispose();
    }
  });
}

for (const kind of ['canvas', 'phaser']) {
  test(`GH-46 AC-16 ${kind} protects instance and resource state during sink callbacks`, () => {
    let instance, reentries = 0;
    const events = [];
    const diagnosticSink = value => {
      events.push({ ...value });
      for (const action of [() => instance.setState('value', 'changed'), () => instance.dispose()]) {
        assert.throws(action, /reentrant/i);
        reentries++;
      }
    };
    const made = create(kind, document(), { images: true, diagnosticSink });
    instance = made.instance;
    instance.setState('value', 'old');
    const bad = instance.replace({ ...document(), version: 99 });
    assert.equal(bad.diagnostic.code, 'unsupported-version');
    assert.equal(instance.getState('value'), 'old');
    const slot = instance.resourcesFor('image');
    const retry = slot.complete(slot.begin('main', { fallbackId: 'other' }), { kind: 'failure', cause: 'missing' });
    assert.equal(retry.kind, 'retry');
    assert.deepEqual(events.map(event => event.code), ['unsupported-version', 'resource-fallback']);
    assert.equal(reentries, 4);
    instance.dispose();
    let released = 0;
    assert.equal(slot.complete(retry.ticket, { kind: 'success', lease: { resource: {}, release() { released++; } } }).kind, 'ignored');
    assert.equal(released, 1);
    assert.equal(events.length, 2);
  });
  test(`GH-46 AC-16 ${kind} preserves failure cause when a sink throws`, () => {
    let calls = 0;
    const made = create(kind, document(), { diagnosticSink() { calls++; throw null; } });
    const result = made.instance.replace({ ...document(), version: 99 });
    assert.equal(result.diagnostic.code, 'unsupported-version');
    assert.match(result.diagnostic.cause, /99/);
    assert.match(result.diagnostic.cause, /null/);
    assert.equal(calls, 1);
    made.instance.dispose();
  });
}

for (const kind of ['canvas', 'phaser']) {
  test(`GH-46 AC-16 ${kind} delivers font warnings once per fallback period`, () => {
    let status = 'failed';
    const seen = [];
    const doc = document();
    doc.root.children.push({ id: 'caption', kind: 'label', text: 'hello', layout: { x: 0, y: 0, width: 20, height: 20 }, children: [] });
    const text = { fontId: 'main', fallbackFontId: 'fallback', host: { status: id => id === 'main' ? status : 'ready', measure: () => ({ width: 1, height: 1 }), draw() {} } };
    const instance = create(kind, doc, { text, diagnosticSink: event => seen.push(event.code) }).instance;
    assert.equal(instance.render().ok, true);
    assert.equal(instance.render().ok, true);
    assert.deepEqual(seen, ['font-unavailable', 'font-fallback']);
    status = 'ready';
    assert.equal(instance.render().ok, true);
    status = 'failed';
    assert.equal(instance.render().ok, true);
    assert.deepEqual(seen, ['font-unavailable', 'font-fallback', 'font-unavailable', 'font-fallback']);
    instance.dispose();
  });
  test(`GH-46 AC-16 ${kind} stops font fallback after a throwing sink`, () => {
    let instance, called = 0, measured = 0, drawn = 0;
    const doc = document();
    doc.root.children.push({ id: 'caption', kind: 'label', text: 'hello', layout: { x: 0, y: 0, width: 20, height: 20 }, children: [] });
    const text = { fontId: 'main', fallbackFontId: 'fallback', host: { status: id => id === 'main' ? 'failed' : 'ready', measure() { measured++; return { width: 1, height: 1 }; }, draw() { drawn++; } } };
    instance = create(kind, doc, { text, diagnosticSink() { called++; assert.throws(() => instance.dispose(), /reentrant/i); throw undefined; } }).instance;
    const result = instance.render();
    assert.equal(result.diagnostic.code, 'diagnostic-sink-failed');
    assert.match(result.diagnostic.cause, /main/);
    assert.match(result.diagnostic.cause, /fallback/);
    assert.match(result.diagnostic.cause, /undefined/);
    assert.equal(called, 1);
    assert.equal(measured, 0);
    assert.equal(drawn, 0);
    instance.dispose();
  });
}

for (const kind of ['canvas', 'phaser']) {
  test(`GH-46 AC-16 ${kind} captures capability requirements before sink getter`, () => {
    const required = [{ name: 'morph.future', version: 1 }];
    const options = { required, get diagnosticSink() { required.length = 0; return () => {}; } };
    options.context = context();
    options.scene = { add: { graphics: () => ({ clear() {}, fillStyle() {}, fillRect() {}, destroy() {} }) } };
    const result = kind === 'canvas' ? createCanvasBackend(document(), options) : createPhaserBackend(document(), options);
    assert.equal(result.diagnostic.code, 'unsupported-capability');
    assert.equal(result.diagnostic.cause, 'morph.future');
  });
}

test('GH-46 AC-16 phaser reports surface validation errors while guarding reentry', () => {
  const surface = { width: 100, height: 80, getContext: context };
  const image = { setOrigin() {}, setCrop() {}, setVisible() {}, destroy() {} };
  const scene = { textures: { exists: () => false, addCanvas: () => ({ refresh() {} }), remove() {} }, make: { image: () => image }, add: { existing() {} } };
  const events = [];
  let instance;
  const result = createPhaserBackend(document(), { scene, surface, textureKey: 'surface-errors', diagnosticSink(event) { events.push(event.code); assert.throws(() => instance.dispose(), /reentrant/i); } });
  instance = result.instance;
  const oversized = { ...document(), viewport: { width: 101, height: 80 } };
  assert.equal(instance.replace(oversized).diagnostic.code, 'invalid-surface');
  surface.width = 99;
  assert.equal(instance.render().diagnostic.code, 'invalid-surface');
  assert.deepEqual(events, ['invalid-surface', 'invalid-surface']);
  instance.dispose();
});

test('GH-46 AC-16 Phaser graphics forwards error diagnostics and rejects sink reentry', () => {
  const events = [];
  let instance;
  const scene = { add: { graphics: () => ({ clear() {}, fillStyle() {}, fillRect() {}, destroy() {} }) } };
  instance = createPhaserBackend(document(), { scene, diagnosticSink(event) { events.push(event.code); assert.throws(() => instance.dispose(), /reentrant/i); } }).instance;
  assert.equal(instance.replace({ ...document(), version: 99 }).diagnostic.code, 'unsupported-version');
  assert.equal(instance.keyDown('Escape').diagnostic.code, 'unsupported-key');
  assert.deepEqual(events, ['unsupported-version', 'unsupported-key']);
  instance.dispose();
});

test('GH-46 AC-16 resource fallback failure identifies its node', () => {
  const instance = create('canvas', document(), { images: true }).instance;
  const slot = instance.resourcesFor('portrait');
  const result = slot.complete(slot.begin('missing', { fallbackId: 'default' }), { kind: 'failure', cause: 'not found' });
  assert.equal(result.diagnostic.code, 'diagnostic-required');
  assert.equal(result.diagnostic.nodeId, 'portrait');
  instance.dispose();
});

test('GH-46 AC-16 resource lookup never inspects host resource properties', () => {
  const seen = [];
  const instance = create('canvas', document(), { images: true, diagnosticSink: diagnostic => seen.push(diagnostic) }).instance;
  const slot = instance.resourcesFor('portrait');
  const resource = { get kind() { throw new Error('host resource inspected'); } };
  assert.equal(slot.complete(slot.begin('portrait'), { kind: 'success', lease: { resource, release() {} } }).kind, 'applied');
  assert.equal(slot.current, resource);
  assert.deepEqual(seen, []);
  instance.dispose();
});

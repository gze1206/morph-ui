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
        options.text = { fontId: scenario.primaryId, fallbackFontId: scenario.fallbackId, host: { status: id => id === scenario.primaryId ? { status: 'failed', cause: scenario.primaryCause } : 'ready', measure() { measured++; return { width: 1, height: 1 }; }, draw() {} } };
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
        assert.equal(Number(outcome.kind === 'retry'), scenario.started, scenario.id);
        if (outcome.kind === 'retry') assert.equal(outcome.ticket.id, scenario.fallbackId);
      }
      const code = outcome.ok === true ? 'ok' : outcome.kind === 'retry' || outcome.kind === 'ignored' ? outcome.kind : outcome.diagnostic?.code;
      assert.equal(code, scenario.expectedCode, `${kind}: ${scenario.id}`);
      if (scenario.emittedCodes) {
        assert.deepEqual(emitted.map(value => value.code), scenario.emittedCodes, scenario.id);
        for (const event of emitted) {
          assert.equal(event.severity, 'warning', scenario.id);
          assert.equal(event.field, scenario.operation === 'font-fallback' ? 'font' : 'resource', scenario.id);
          assert.equal(event.cause, event.code === 'font-unavailable' ? scenario.primaryCause : scenario.fallbackId, scenario.id);
        }
      } else assert.equal(emitted.length, scenario.emitted, scenario.id);
      if (outcome.diagnostic) {
        assert.equal(outcome.diagnostic.severity, 'error', scenario.id);
        assert.equal(outcome.diagnostic.field, scenario.field ?? (scenario.operation === 'font-fallback' ? 'font' : 'resource'), scenario.id);
        if (scenario.cause) assert.match(outcome.diagnostic.cause, new RegExp(scenario.cause), scenario.id);
        if (scenario.expectedCode === 'diagnostic-required' || scenario.expectedCode === 'diagnostic-sink-failed') {
          assert.ok(outcome.diagnostic.cause.includes(scenario.primaryCause), scenario.id);
          assert.ok(outcome.diagnostic.cause.includes(scenario.fallbackId), scenario.id);
        }
      }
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
  test(`GH-46 AC-16 ${kind} delivers font warnings for every fallback preparation`, () => {
    let status = 'failed';
    const seen = [];
    const doc = document();
    doc.root.children.push({ id: 'caption', kind: 'label', text: 'hello', layout: { x: 0, y: 0, width: 20, height: 20 }, children: [] });
    const text = { fontId: 'main', fallbackFontId: 'fallback', host: { status: id => id === 'main' ? status : 'ready', measure: () => ({ width: 1, height: 1 }), draw() {} } };
    const instance = create(kind, doc, { text, diagnosticSink: event => seen.push(event.code) }).instance;
    assert.equal(instance.render().ok, true);
    assert.equal(instance.render().ok, true);
    assert.deepEqual(seen, ['font-unavailable', 'font-fallback', 'font-unavailable', 'font-fallback']);
    status = 'ready';
    assert.equal(instance.render().ok, true);
    status = 'failed';
    assert.equal(instance.render().ok, true);
    assert.deepEqual(seen, ['font-unavailable', 'font-fallback', 'font-unavailable', 'font-fallback', 'font-unavailable', 'font-fallback']);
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
  const borrowed = { resource, release() {} };
  assert.equal(slot.complete(slot.begin('portrait'), { kind: 'success', lease: borrowed }).kind, 'applied');
  assert.equal(slot.current, borrowed);
  assert.deepEqual(seen, []);
  instance.dispose();
});

for (const kind of ['canvas', 'phaser']) {
  test(`GH-46 AC-16 ${kind} suppresses stale completion diagnostics after replace`, () => {
    const seen = [];
    const instance = create(kind, document(), { images: true, diagnosticSink: event => seen.push(event.code) }).instance;
    const slot = instance.resourcesFor('portrait');
    const late = slot.begin('old', { fallbackId: 'fallback' });
    assert.equal(instance.replace(document()).ok, true);
    let releases = 0;
    const result = slot.complete(late, { kind: 'success', lease: { resource: {}, release() { releases++; throw null; } } });
    assert.equal(result.diagnostic.code, 'resource-release-failed');
    assert.equal(releases, 1);
    assert.deepEqual(seen, []);
    const invalid = slot.complete(late, { kind: 'bogus' });
    assert.equal(invalid.diagnostic.code, 'resource-invalid');
    assert.deepEqual(seen, []);
    const fallback = slot.complete(late, { kind: 'failure', cause: 'missing' });
    assert.equal(fallback.kind, 'ignored');
    assert.deepEqual(seen, []);
    instance.dispose();
  });
  test(`GH-46 AC-16 ${kind} blocks resource facade reentry in sink`, () => {
    let slot, ticket, attempts = 0;
    const instance = create(kind, document(), { images: true, diagnosticSink() {
      for (const action of [() => slot.begin('inner'), () => slot.complete(ticket, { kind: 'failure' }), () => slot.cancel()]) {
        assert.throws(action, /reentrant/i);
        attempts++;
      }
    } }).instance;
    slot = instance.resourcesFor('portrait');
    ticket = slot.begin('old', { fallbackId: 'fallback' });
    assert.equal(slot.complete(ticket, { kind: 'failure', cause: 'missing' }).kind, 'retry');
    assert.equal(attempts, 3);
    instance.dispose();
  });
  test(`GH-46 AC-16 ${kind} converts unprintable unsupported keys to diagnostics`, () => {
    const seen = [];
    const instance = create(kind, document(), { diagnosticSink: event => seen.push(event) }).instance;
    const result = instance.keyDown({ toString() { throw null; } });
    assert.equal(result.ok, false);
    assert.equal(result.diagnostic.code, 'invalid-input');
    assert.equal(result.diagnostic.field, 'key');
    assert.equal(result.diagnostic.cause, 'null');
    assert.equal(seen.length, 1);
    assert.equal(instance.getState('safe'), undefined);
    instance.dispose();
  });
}
test('GH-46 AC-16 Phaser delivers creation errors exactly once', () => {
  let calls = 0;
  const result = createPhaserBackend({ ...document(), version: 99 }, { scene: {}, diagnosticSink(event) { calls++; assert.equal(event.code, 'unsupported-version'); throw null; } });
  assert.equal(result.diagnostic.code, 'unsupported-version');
  assert.match(result.diagnostic.cause, /99/);
  assert.match(result.diagnostic.cause, /null/);
  assert.equal(calls, 1);
});
for (const kind of ['canvas', 'phaser']) {
  test(`GH-46 AC-16 ${kind} preserves requirement failure when sink getter also throws`, () => {
    const options = { get required() { throw 'requirement'; }, get diagnosticSink() { throw 'sink'; } };
    const result = kind === 'canvas' ? createCanvasBackend(document(), options) : createPhaserBackend(document(), options);
    assert.equal(result.diagnostic.field, 'required');
    assert.equal(result.diagnostic.cause, 'requirement');
  });
  test(`GH-46 AC-16 ${kind} contains throwing font status getters`, () => {
    const seen = [];
    const doc = document();
    doc.root.children.push({ id: 'caption', kind: 'label', text: 'x', layout: { x: 0, y: 0, width: 10, height: 10 }, children: [] });
    const host = { status() { return { get status() { throw null; } }; }, measure() { throw new Error('unexpected'); }, draw() {} };
    const instance = create(kind, doc, { text: { host, fontId: 'main' }, diagnosticSink: event => seen.push(event) }).instance;
    const result = instance.render();
    assert.equal(result.diagnostic.code, 'font-status-failed');
    assert.equal(result.diagnostic.cause, 'null');
    assert.equal(seen.length, 1);
    instance.dispose();
  });
}
for (const kind of ['canvas', 'phaser']) {
  test(`GH-46 AC-16 ${kind} preserves host font failure causes without a usable fallback`, () => {
    for (const useFallback of [false, true]) {
      const source = document();
      source.root.children.push({ id: 'caption', kind: 'label', text: 'x', layout: { x: 0, y: 0, width: 10, height: 10 }, children: [] });
      const host = { status: id => ({ status: 'failed', cause: id === 'main' ? 'primary gone' : 'fallback gone' }), measure() { throw new Error('unexpected'); }, draw() {} };
      const options = { text: { host, fontId: 'main', ...(useFallback ? { fallbackFontId: 'fallback' } : {}) } };
      const instance = create(kind, source, options).instance;
      const result = instance.render();
      assert.equal(result.diagnostic.code, 'font-failed');
      assert.match(result.diagnostic.cause, /primary gone/);
      if (useFallback) assert.match(result.diagnostic.cause, /fallback gone/);
      instance.dispose();
    }
  });
  test(`GH-46 AC-16 ${kind} preserves font failure after measurement`, () => {
    const source = document();
    source.root.children.push({ id: 'caption', kind: 'label', text: 'x', layout: { x: 0, y: 0, width: 10, height: 10 }, children: [] });
    let calls = 0;
    const host = { status() { return ++calls === 1 ? 'ready' : { status: 'failed', cause: 'font disappeared' }; }, measure: () => ({ width: 1, height: 1 }), draw() { throw new Error('unexpected'); } };
    const instance = create(kind, source, { text: { host, fontId: 'main' } }).instance;
    const result = instance.render();
    assert.equal(result.diagnostic.code, 'font-failed');
    assert.equal(result.diagnostic.cause, 'font disappeared');
    instance.dispose();
  });
}

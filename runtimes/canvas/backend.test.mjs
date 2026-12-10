import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createCanvasBackend } from './backend.mjs';

const testContext = (extra = {}) => ({ save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {}, drawImage() {}, ...extra });

const document = () => ({
  version: 1, name: 'canvas', viewport: { width: 100, height: 80 },
  root: { id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, children: [] },
});

test('GH-46 AC-10 Canvas lifecycle rejects invalid creation and replacement', () => {
  const unsupported = createCanvasBackend({ ...document(), version: 99 }, { context: testContext() });
  assert.equal(unsupported.ok, false);
  assert.deepEqual(unsupported.diagnostic, { code: 'unsupported-version', severity: 'error', nodeId: null, field: 'version', cause: '99' });
  const missing = createCanvasBackend(document(), { context: testContext(), required: [{ name: 'morph.unknown', version: 1 }] });
  assert.equal(missing.ok, false);
  assert.equal(missing.diagnostic.code, 'unsupported-capability');
  assert.equal(missing.diagnostic.field, 'capability');
  const initial = document();
  const result = createCanvasBackend(initial, { context: testContext() });
  assert.equal(result.ok, true);
  const instance = result.instance;
  initial.name = 'mutated';
  assert.equal(instance.document.name, 'canvas');
  instance.setState('gold', '7');
  const rejected = instance.replace({ ...document(), version: 99 });
  assert.equal(rejected.ok, false);
  assert.equal(rejected.diagnostic.field, 'version');
  assert.equal(instance.document.name, 'canvas');
  assert.equal(instance.getState('gold'), '7');
  assert.equal(instance.replace({ ...document(), name: 'next' }).ok, true);
  assert.equal(instance.document.name, 'next');
  assert.equal(instance.getState('gold'), '7');
  instance.dispose();
  instance.dispose();
  assert.throws(() => instance.getState('gold'), /disposed/i);
});

test('GH-46 AC-10 Canvas paints in order with inherited clip and visibility', () => {
  const calls = [];
  const context = {
    save() { calls.push(['save']); }, restore() { calls.push(['restore']); },
    clearRect(...rect) { calls.push(['clear', ...rect]); },
    beginPath() {}, rect(...rect) { calls.push(['clip-rect', ...rect]); }, clip() {},
    fillRect(...rect) { calls.push(['fill', this.fillStyle, ...rect]); },
  };
  const source = document();
  source.root.style = { background: '#112233', clip: true };
  source.root.layout = { x: 3, y: 4, width: 30, height: 30 };
  source.root.children = [{ id: 'child', kind: 'panel', layout: { x: 5, y: 6, width: 40, height: 20 }, style: { background: '#ff000080' }, bind: { visible: 'open' }, children: [] }];
  const created = createCanvasBackend(source, { context, required: [{ name: 'morph.render', version: 1 }] });
  assert.equal(created.ok, true);
  const instance = created.instance;
  assert.deepEqual(instance.render(), { ok: true });
  assert.deepEqual(calls.filter(call => call[0] === 'fill'), [
    ['fill', '#112233', 3, 4, 30, 30], ['fill', '#ff000080', 8, 10, 40, 20],
  ]);
  assert.ok(calls.some(call => JSON.stringify(call) === JSON.stringify(['clip-rect', 3, 4, 30, 30])));
  calls.length = 0;
  instance.setState('open', 'false');
  instance.render();
  assert.deepEqual(calls.filter(call => call[0] === 'fill'), [['fill', '#112233', 3, 4, 30, 30]]);
  instance.dispose();
});

test('GH-46 AC-10 Canvas rejects unsupported semantics without replacing the active document', () => {
  const original = document();
  const created = createCanvasBackend(original, { context: testContext() });
  assert.equal(created.ok, true);
  const cases = [
    [{ id: 'image', kind: 'panel', layout: { x: 0, y: 0, width: 10, height: 10 }, style: { image: 'ui.png' }, children: [] }, 'style.image'],
    [{ id: 'caption', kind: 'label', text: 'hello', layout: { x: 0, y: 0, width: 10, height: 10 }, children: [] }, 'text'],
    [{ id: 'icon', kind: 'icon', icon: 'gold', layout: { x: 0, y: 0, width: 10, height: 10 }, children: [] }, 'icon'],
    [{ id: 'tint', kind: 'panel', style: { imageTint: '#ffffff' }, layout: { x: 0, y: 0, width: 10, height: 10 }, children: [] }, 'style.imageTint'],
  ];
  for (const [child, field] of cases) {
    const candidate = document();
    candidate.root.children = [child];
    const result = created.instance.replace(candidate);
    assert.equal(result.ok, false, field);
    assert.equal(result.diagnostic.code, 'unsupported-feature');
    assert.equal(result.diagnostic.nodeId, child.id);
    assert.equal(result.diagnostic.field, field);
    assert.equal(created.instance.document.name, 'canvas');
  }
  created.instance.dispose();
});

test('GH-46 AC-10 Canvas icon uses text fallback or its image', () => {
  const calls = [];
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {}, drawImage() { calls.push('image'); } };
  const host = { status: () => 'ready', measure: (_, value) => { calls.push(`measure:${value}`); return { width: 1, height: 1 }; }, draw: (_, value) => calls.push(`text:${value}`) };
  const source = document();
  source.root.children = [{ id: 'icon', kind: 'icon', icon: 'gold', layout: { x: 0, y: 0, width: 10, height: 10 }, children: [] }];
  const result = createCanvasBackend(source, { context, text: { host, fontId: 'main' }, images: true });
  assert.equal(result.ok, true);
  assert.equal(result.instance.render().ok, true);
  assert.deepEqual(calls, ['measure:gold', 'text:gold']);
  const imaged = structuredClone(source);
  imaged.root.children[0].style = { image: 'icon.png' };
  assert.equal(result.instance.replace(imaged).ok, true);
  const slot = result.instance.resourcesFor('icon');
  slot.complete(slot.begin('icon.png'), { kind: 'success', lease: { resource: {}, release() {} } });
  calls.length = 0;
  assert.equal(result.instance.render().ok, true);
  assert.deepEqual(calls, ['image']);
  const bound = structuredClone(source);
  bound.root.children[0].bind = { image: 'selected' };
  assert.equal(result.instance.replace(bound).ok, true);
  result.instance.setState('selected', 'bound.png');
  slot.complete(slot.begin('bound.png'), { kind: 'success', lease: { resource: {}, release() {} } });
  calls.length = 0;
  assert.equal(result.instance.render().ok, true);
  assert.deepEqual(calls, ['image']);
  result.instance.dispose();
});

test('GH-46 AC-10 Canvas image icon does not require a text host', () => {
  const source = document();
  source.root.children = [{ id: 'icon', kind: 'icon', icon: 'gold', style: { image: 'gold.png' }, layout: { x: 0, y: 0, width: 10, height: 10 }, children: [] }];
  const created = createCanvasBackend(source, { context: testContext(), images: true });
  assert.equal(created.ok, true);
  created.instance.dispose();
});

test('GH-46 AC-10 Canvas reports tint pixel access failures before drawing', () => {
  const old = globalThis.OffscreenCanvas;
  let cleared = 0;
  globalThis.OffscreenCanvas = class {
    getContext() { return { drawImage() {}, getImageData() { throw null; } }; }
  };
  try {
    const context = testContext({ clearRect() { cleared++; } });
    const source = document();
    source.root.children = [{ id: 'art', kind: 'panel', layout: { x: 0, y: 0, width: 10, height: 10 }, style: { image: 'a', imageTint: '#ff0000' }, children: [] }];
    const instance = createCanvasBackend(source, { context, images: true }).instance;
    const slot = instance.resourcesFor('art');
    slot.complete(slot.begin('a'), { kind: 'success', lease: { resource: { width: 1, height: 1 }, release() {} } });
    const result = instance.render();
    assert.equal(result.diagnostic.code, 'image-tint-failed');
    assert.equal(result.diagnostic.field, 'style.imageTint');
    assert.equal(result.diagnostic.nodeId, 'art');
    assert.equal(result.diagnostic.cause, 'null');
    assert.equal(cleared, 0);
    instance.dispose();
  } finally { globalThis.OffscreenCanvas = old; }
});

test('GH-46 AC-10 Canvas shared fixture preserves clipped input and focus', () => {
  const fixture = JSON.parse(readFileSync(new URL('../../tests/fixtures/phase2/wrappers.json', import.meta.url)));
  const created = createCanvasBackend(fixture, { context: testContext(), required: [{ name: 'morph.pointer', version: 1 }, { name: 'morph.keyboard.activate', version: 1 }] });
  assert.equal(created.ok, true);
  const instance = created.instance;
  const points = [[7, 11], [16, 15], [32, 15], [34, 15], [16, 32]];
  const expected = [
    { id: 'example/outer/inner/lower', event: 'lower.click' },
    { id: 'example/outer/inner/upper', event: 'upper.click' },
    { id: 'example/outer/inner/upper', event: 'upper.click' }, null, null,
  ];
  assert.deepEqual(points.map(([x, y]) => instance.clickAt(x, y)), expected);
  assert.deepEqual(instance.clickAt(16, 15), expected[1]);
  assert.deepEqual(instance.keyDown('Enter'), { ok: true, event: expected[1] });
  assert.equal(instance.keyDown('Tab').diagnostic.code, 'unsupported-key');
  instance.setState('open', 'false');
  assert.deepEqual(points.map(([x, y]) => instance.clickAt(x, y)), points.map(() => null));
  assert.deepEqual(instance.keyDown('Enter'), { ok: true, event: null });
  instance.dispose();
});

test('GH-46 AC-10 Canvas clips the full frame to the viewport', () => {
  const clips = [];
  const context = {
    save() {}, restore() {}, clearRect() {}, beginPath() {}, clip() {}, fillRect() {},
    rect(...rect) { clips.push(rect); },
  };
  const source = document();
  source.root.layout = { x: -20, y: -20, width: 150, height: 150 };
  source.root.style = { background: '#112233' };
  const { instance } = createCanvasBackend(source, { context });
  assert.deepEqual(instance.render(), { ok: true });
  assert.deepEqual(clips[0], [0, 0, 100, 80]);
  instance.dispose();
});

test('GH-46 AC-17 Canvas rejects malformed capability values without exposing them', () => {
  for (const capability of [undefined, null, 42, '', Object.create(null)]) {
    const result = createCanvasBackend(document(), { context: testContext(), required: [capability] });
    assert.equal(result.ok, false);
    assert.equal(result.diagnostic.code, 'invalid-capability-name');
    assert.equal(result.diagnostic.field, 'capability');
    assert.equal(result.diagnostic.cause, 'Invalid capability name.');
  }
});

test('GH-46 AC-10 Canvas diagnoses throwing capability iterators', () => {
  const required = [];
  Object.defineProperty(required, Symbol.iterator, { get() { throw null; } });
  const result = createCanvasBackend(document(), { context: testContext(), required });
  assert.equal(result.diagnostic.code, 'invalid-capabilities');
  assert.equal(result.diagnostic.field, 'capability');
  assert.equal(result.diagnostic.cause, 'null');
});

test('GH-46 AC-10 Canvas diagnoses revoked capability arrays and throwing options', () => {
  const proxy = Proxy.revocable([], {}); proxy.revoke();
  const revoked = createCanvasBackend(document(), { context: testContext(), required: proxy.proxy });
  assert.equal(revoked.diagnostic.code, 'invalid-capabilities');
  assert.equal(revoked.diagnostic.field, 'capability');
  const options = { get required() { throw null; } };
  const thrown = createCanvasBackend(document(), options);
  assert.equal(thrown.diagnostic.code, 'invalid-host');
  assert.equal(thrown.diagnostic.field, 'required');
  assert.equal(thrown.diagnostic.cause, 'null');
  assert.equal(createCanvasBackend(document(), null).diagnostic.field, 'options');
});

test('GH-46 AC-10 Canvas requires children arrays and preserves valid state on rejection', () => {
  const { instance } = createCanvasBackend(document(), { context: testContext() });
  instance.setState('gold', '7');
  for (const children of [undefined, null]) {
    const candidate = document();
    candidate.root.children = children;
    const result = instance.replace(candidate);
    assert.equal(result.ok, false);
    assert.equal(result.diagnostic.code, 'invalid-document');
    assert.equal(result.diagnostic.nodeId, 'root');
    assert.equal(result.diagnostic.field, 'children');
    assert.equal(instance.getState('gold'), '7');
    assert.deepEqual(instance.document.root.children, []);
  }
  instance.dispose();
});

test('GH-46 AC-10 Canvas width binding uses invariant finite decimal strings', () => {
  const widths = [];
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect(x, y, width) { widths.push(width); } };
  const source = document();
  source.root.style = { background: '#112233' };
  source.root.bind = { width: 'ratio' };
  const { instance } = createCanvasBackend(source, { context });
  for (const [value, expected] of [['   ', 100], ['0x1', 100], ['.25', 25], ['-1', 0], ['2', 100]]) {
    instance.setState('ratio', value);
    assert.equal(instance.render().ok, true);
    assert.equal(widths.at(-1), expected, value);
  }
  instance.dispose();
});

test('GH-46 AC-10 Canvas reports snapshot failure without replacing the active document', () => {
  const created = createCanvasBackend(document(), { context: testContext() });
  const candidate = document();
  candidate.extra = () => {};
  const result = created.instance.replace(candidate);
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'invalid-document');
  assert.equal(result.diagnostic.field, 'document');
  assert.equal(created.instance.document.name, 'canvas');
  assert.equal(createCanvasBackend(candidate, { context: testContext() }).ok, false);
  created.instance.dispose();
});

test('GH-46 AC-10 Canvas rejects host reentrancy and reports host failure', () => {
  let instance;
  let reentrant;
  const context = {
    save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {},
    fillRect() {
      try { instance.setState('gold', '2'); } catch (error) { reentrant = error.message; }
      throw new Error('host failed');
    },
  };
  const source = document();
  source.root.style = { background: '#112233' };
  instance = createCanvasBackend(source, { context }).instance;
  const result = instance.render();
  assert.match(reentrant, /reentrant/i);
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'render-failed');
  assert.match(result.diagnostic.cause, /host failed/);
  instance.setState('gold', '7');
  assert.equal(instance.getState('gold'), '7');
  instance.dispose();
});

test('GH-46 AC-10 Canvas guards replacement snapshot callbacks', () => {
  for (const operation of ['state', 'dispose']) {
    const instance = createCanvasBackend(document(), { context: testContext() }).instance;
    instance.setState('score', 'old');
    const candidate = document();
    if (operation === 'state') candidate.version = 99;
    let rejected = false;
    Object.defineProperty(candidate, 'name', {
      enumerable: true,
      get() {
        try {
          if (operation === 'state') instance.setState('score', 'changed');
          else instance.dispose();
        } catch (error) { rejected = /reentrant/i.test(error.message); }
        return 'candidate';
      },
    });
    const result = instance.replace(candidate);
    assert.equal(rejected, true, operation);
    assert.equal(result.ok, operation === 'dispose');
    if (operation === 'state') assert.equal(result.diagnostic.code, 'unsupported-version');
    assert.equal(instance.getState('score'), 'old');
    assert.equal(instance.document.name, operation === 'dispose' ? 'candidate' : 'canvas');
    instance.dispose();
  }
});

test('GH-46 AC-10 Canvas releases replacement guard after a throwing getter', () => {
  const instance = createCanvasBackend(document(), { context: testContext() }).instance;
  instance.setState('score', 'old');
  const candidate = document();
  Object.defineProperty(candidate, 'name', { enumerable: true, get() { instance.setState('score', 'changed'); return 'candidate'; } });
  const result = instance.replace(candidate);
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'invalid-document');
  assert.match(result.diagnostic.cause, /reentrant/i);
  assert.equal(instance.getState('score'), 'old');
  assert.equal(instance.replace(document()).ok, true);
  instance.dispose();
});

test('GH-46 AC-10 Canvas diagnoses null and undefined snapshot exceptions', () => {
  for (const thrown of [null, undefined]) {
    const instance = createCanvasBackend(document(), { context: testContext() }).instance;
    instance.setState('score', 'old');
    const candidate = document();
    Object.defineProperty(candidate, 'name', { enumerable: true, get() { throw thrown; } });
    const result = instance.replace(candidate);
    assert.equal(result.ok, false);
    assert.equal(result.diagnostic.code, 'invalid-document');
    assert.equal(result.diagnostic.field, 'document');
    assert.equal(result.diagnostic.cause, String(thrown));
    assert.equal(instance.getState('score'), 'old');
    assert.equal(instance.document.name, 'canvas');
    assert.equal(instance.replace(document()).ok, true);
    instance.dispose();
  }
});

test('GH-46 AC-10 Canvas diagnoses null and undefined host exceptions', () => {
  for (const thrown of [null, undefined]) {
    const context = testContext({ save() { throw thrown; } });
    const instance = createCanvasBackend(document(), { context }).instance;
    const result = instance.render();
    assert.equal(result.ok, false);
    assert.equal(result.diagnostic.code, 'render-failed');
    assert.equal(result.diagnostic.cause, String(thrown));
    instance.dispose();
  }
});

test('GH-46 AC-10 Canvas text reports readiness and preserves measured policy', () => {
  const source = document();
  source.root.children = [{ id: 'caption', kind: 'label', text: 'Hello', layout: { x: 5, y: 6, width: 40, height: 20 }, style: { fontSize: 12 }, children: [] }];
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {} };
  let status = 'pending';
  const measured = [], drawn = [];
  const host = {
    status(id) { return id === 'fallback' ? 'ready' : status; },
    measure(policy, text) { measured.push([policy, text]); return { width: 24, height: 12 }; },
    draw(policy, text, size, box) { drawn.push([policy, text, size, box]); },
  };
  const result = createCanvasBackend(source, { context, diagnosticSink() {}, required: [{ name: 'ext.morph.text', version: 1 }], text: { host, fontId: 'main', fallbackFontId: 'fallback', scale: 2 } });
  assert.equal(result.ok, true);
  const instance = result.instance;
  assert.equal(instance.render().diagnostic.code, 'font-pending');
  assert.equal(measured.length, 0);
  assert.equal(drawn.length, 0);
  status = 'failed';
  assert.equal(instance.render().ok, true);
  assert.deepEqual(measured[0][0], { fontId: 'fallback', scale: 2, wrapWidth: 40, fontSize: 12 });
  assert.equal(measured[0][1], 'Hello');
  assert.equal(drawn[0][0], measured[0][0]);
  assert.deepEqual(drawn[0][2], { width: 24, height: 12 });
  assert.deepEqual(drawn[0][3], { x: 5, y: 6, width: 40, height: 20 });
  instance.dispose();
});

test('GH-46 AC-10 Canvas passes text binding and presentation to the host', () => {
  const source = document();
  source.root.children = [{ id: 'caption', kind: 'label', text: '', bind: { text: 'Gold {score}' }, layout: { x: 5, y: 6, width: 40, height: 20 }, style: { color: '#12345680', textAlign: 'right', verticalAlign: 'bottom' }, children: [] }];
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {} };
  let observed;
  const host = {
    status() { return 'ready'; },
    measure() { return { width: 10, height: 10 }; },
    draw(policy, text, size, box, ctx, style) { observed = { text, ctx, style }; },
  };
  const instance = createCanvasBackend(source, { context, text: { host, fontId: 'main' } }).instance;
  instance.setState('score', '7');
  assert.equal(instance.render().ok, true);
  assert.equal(observed.text, 'Gold 7');
  assert.equal(observed.ctx, context);
  assert.deepEqual(observed.style, { color: '#12345680', textAlign: 'right', verticalAlign: 'bottom' });
  instance.dispose();
});

test('GH-46 AC-10 Canvas clips text to its node bounds', () => {
  const source = document();
  source.root.children = [{ id: 'caption', kind: 'label', text: 'Overflow', layout: { x: 5, y: 6, width: 40, height: 20 }, children: [] }];
  const clips = [];
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect(...rect) { clips.push(rect); }, clip() {}, fillRect() {} };
  const host = { status() { return 'ready'; }, measure() { return { width: 100, height: 10 }; }, draw() { assert.deepEqual(clips.at(-1), [5, 6, 40, 20]); } };
  const instance = createCanvasBackend(source, { context, text: { host, fontId: 'main' } }).instance;
  assert.equal(instance.render().ok, true);
  instance.dispose();
});

test('GH-46 AC-10 Canvas snapshots text metrics once before drawing', () => {
  const source = document();
  source.root.children = [{ id: 'caption', kind: 'label', text: 'A', layout: { x: 0, y: 0, width: 40, height: 20 }, children: [] }];
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {} };
  let reads = 0, size;
  const host = {
    status() { return 'ready'; },
    measure() { return { get width() { return ++reads === 1 ? 20 : 60; }, height: 10 }; },
    draw(policy, text, measured) { size = measured; },
  };
  const instance = createCanvasBackend(source, { context, text: { host, fontId: 'main' } }).instance;
  assert.equal(instance.render().ok, true);
  assert.equal(reads, 1);
  assert.deepEqual(size, { width: 20, height: 10 });
  instance.dispose();
});

test('GH-46 AC-10 Canvas rejects font changes and host reentrancy during text', () => {
  const source = document();
  source.root.children = [{ id: 'caption', kind: 'label', text: 'A', layout: { x: 0, y: 0, width: 40, height: 20 }, children: [] }];
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {} };
  let instance, checks = 0, draws = 0, blocked = false;
  const host = {
    status() { return ++checks === 1 ? 'ready' : 'failed'; },
    measure() {
      try { instance.setState('score', 'changed'); } catch (error) { blocked = /reentrant/i.test(error.message); }
      return { width: 10, height: 10 };
    },
    draw() { draws++; },
  };
  instance = createCanvasBackend(source, { context, text: { host, fontId: 'main', fallbackFontId: 'fallback' } }).instance;
  instance.setState('score', 'old');
  const result = instance.render();
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'font-failed');
  assert.equal(result.diagnostic.nodeId, 'caption');
  assert.equal(draws, 0);
  assert.equal(blocked, true);
  assert.equal(instance.getState('score'), 'old');
  instance.dispose();
});

test('GH-46 AC-10 Canvas ignores unknown panel text fields', () => {
  const source = document();
  source.root.text = 'Unknown extension';
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {} };
  let measurements = 0;
  const host = { status() { return 'ready'; }, measure() { measurements++; return { width: 1, height: 1 }; }, draw() {} };
  const instance = createCanvasBackend(source, { context, text: { host, fontId: 'main' } }).instance;
  assert.equal(instance.render().ok, true);
  assert.equal(measurements, 0);
  instance.dispose();
});

test('GH-46 AC-10 Canvas text failures are diagnosed without disposing the host', () => {
  const source = document();
  source.root.children = [{ id: 'caption', kind: 'label', text: 'A', layout: { x: 0, y: 0, width: 40, height: 20 }, children: [] }];
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {} };
  const cases = [
    [{ status: () => 'failed', measure() {}, draw() {} }, 'font-failed'],
    [{ status: () => 'unknown', measure() {}, draw() {} }, 'font-status-failed'],
    [{ status: () => { throw null; }, measure() {}, draw() {} }, 'font-status-failed'],
    [{ status: () => 'ready', measure: () => ({ width: NaN, height: 1 }), draw() {} }, 'invalid-text-metrics'],
    [{ status: () => 'ready', measure: () => { throw undefined; }, draw() {} }, 'text-measure-failed'],
    [{ status: () => 'ready', measure: () => ({ width: 1, height: 1 }), draw: () => { throw null; } }, 'text-draw-failed'],
  ];
  for (const [host, code] of cases) {
    let disposed = false;
    host.dispose = () => { disposed = true; };
    const instance = createCanvasBackend(source, { context, text: { host, fontId: 'main' } }).instance;
    const result = instance.render();
    assert.equal(result.ok, false, code);
    assert.equal(result.diagnostic.code, code);
    assert.equal(result.diagnostic.nodeId, 'caption');
    assert.equal(result.diagnostic.field, code.startsWith('font-') ? 'font' : 'text');
    instance.dispose();
    assert.equal(disposed, false);
  }
});

test('GH-46 AC-10 Canvas diagnoses invalid text host accessors', () => {
  const host = { measure() {}, draw() {} };
  Object.defineProperty(host, 'status', { get() { throw null; } });
  const result = createCanvasBackend(document(), { context: testContext(), text: { host, fontId: 'main' } });
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'invalid-host');
  assert.equal(result.diagnostic.field, 'text');
  assert.equal(result.diagnostic.cause, 'null');
});

test('GH-46 AC-10 Canvas restores context changed by text measurement', () => {
  const source = document();
  source.root.children = [{ id: 'caption', kind: 'label', text: 'A', layout: { x: 0, y: 0, width: 40, height: 20 }, children: [] }];
  const stack = [];
  const context = {
    fillStyle: '#010203',
    save() { stack.push(this.fillStyle); }, restore() { this.fillStyle = stack.pop(); },
    clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {},
  };
  const host = { status() { return 'ready'; }, measure() { context.fillStyle = '#ff0000'; return { width: 1, height: 1 }; }, draw() {} };
  const instance = createCanvasBackend(source, { context, text: { host, fontId: 'main' } }).instance;
  assert.equal(instance.render().ok, true);
  assert.equal(context.fillStyle, '#010203');
  assert.equal(stack.length, 0);
  instance.dispose();
});

test('GH-46 AC-10 Canvas resets resource slots on replacement and disposal', () => {
  const instance = createCanvasBackend(document(), { context: testContext() }).instance;
  const left = instance.resourcesFor('left');
  const right = instance.resourcesFor('right');
  assert.equal(left, instance.resourcesFor('left'));
  let releases = 0;
  const active = { resource: {}, release() { releases++; } };
  left.complete(left.begin('active'), { kind: 'success', lease: active });
  const pending = right.begin('pending');
  assert.equal(instance.replace({ ...document(), version: 99 }).ok, false);
  assert.equal(releases, 0);
  assert.equal(pending.signal.aborted, false);
  assert.equal(instance.replace(document()).ok, true);
  assert.equal(releases, 1);
  assert.equal(pending.signal.aborted, true);
  const late = { resource: {}, release() { releases++; } };
  assert.equal(right.complete(pending, { kind: 'success', lease: late }).kind, 'ignored');
  assert.equal(releases, 2);
  const later = left.begin('later');
  instance.dispose();
  assert.equal(later.signal.aborted, true);
  assert.throws(() => left.begin('after'), /disposed/i);
});

test('GH-46 AC-10 resource callbacks cannot reenter the Canvas instance or another slot', () => {
  const instance = createCanvasBackend(document(), { context: testContext() }).instance;
  const left = instance.resourcesFor('left');
  const right = instance.resourcesFor('right');
  let instanceError, otherError;
  const active = { resource: {}, release() {
    try { instance.setState('score', 'changed'); } catch (error) { instanceError = error.message; }
    try { right.begin('nested'); } catch (error) { otherError = error.message; }
  } };
  left.complete(left.begin('active'), { kind: 'success', lease: active });
  assert.equal(instance.replace(document()).ok, true);
  assert.match(instanceError, /reentrant/i);
  assert.match(otherError, /reentrant/i);
  assert.equal(instance.getState('score'), undefined);
  instance.dispose();
});

test('GH-46 AC-10 Canvas draws owned images only for the requested ID', () => {
  const source = document();
  source.root.children = [{ id: 'art', kind: 'panel', layout: { x: 5, y: 6, width: 40, height: 20 }, style: { image: 'main' }, bind: { image: 'artId' }, children: [] }];
  const draws = [];
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {}, drawImage(...args) { draws.push(args); } };
  const created = createCanvasBackend(source, { context, images: true, diagnosticSink() {}, required: [{ name: 'ext.morph.image', version: 1 }] });
  assert.equal(created.ok, true);
  const instance = created.instance;
  const slot = instance.resourcesFor('art');
  assert.equal(instance.render().diagnostic.code, 'resource-pending');
  const retry = slot.complete(slot.begin('main', { fallbackId: 'fallback' }), { kind: 'failure', cause: 'missing' });
  let releases = 0;
  const fallback = { resource: { name: 'fallback' }, release() { releases++; } };
  slot.complete(retry.ticket, { kind: 'success', lease: fallback });
  assert.equal(slot.currentId, 'fallback');
  assert.equal(slot.currentRequestId, 'main');
  assert.equal(instance.render().ok, true);
  assert.deepEqual(draws[0], [fallback.resource, 5, 6, 40, 20]);
  instance.setState('artId', 'next');
  assert.equal(instance.render().diagnostic.code, 'resource-pending');
  assert.equal(draws.length, 1);
  const next = { resource: { name: 'next' }, release() { releases++; } };
  slot.complete(slot.begin('next'), { kind: 'success', lease: next });
  assert.equal(releases, 1);
  assert.equal(instance.render().ok, true);
  assert.deepEqual(draws[1], [next.resource, 5, 6, 40, 20]);
  instance.dispose();
  assert.equal(releases, 2);
});

test('GH-46 AC-10 Canvas attempts every resource cleanup when a lease fails', () => {
  const instance = createCanvasBackend(document(), { context: testContext() }).instance;
  const left = instance.resourcesFor('left'), right = instance.resourcesFor('right');
  let leftReleases = 0, rightReleases = 0;
  const leftLease = { resource: {}, release() { leftReleases++; throw new Error('release failed'); } };
  const rightLease = { resource: {}, release() { rightReleases++; } };
  left.complete(left.begin('left'), { kind: 'success', lease: leftLease });
  right.complete(right.begin('right'), { kind: 'success', lease: rightLease });
  const result = instance.replace(document());
  assert.equal(result.diagnostic.code, 'resource-release-failed');
  assert.match(result.diagnostic.cause, /release failed/);
  assert.equal(leftReleases, 1);
  assert.equal(rightReleases, 1);
  assert.equal(instance.document.name, 'canvas');
  instance.dispose();
  assert.equal(leftReleases, 1);
  assert.equal(rightReleases, 1);
});

test('GH-46 AC-10 Canvas draws nine-slice source and destination regions', () => {
  const source = document();
  source.root.children = [{ id: 'art', kind: 'panel', layout: { x: 5, y: 6, width: 40, height: 20 }, style: { image: 'frame', imageSlice: [1, 1, 1, 1] }, children: [] }];
  const draws = [];
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {}, drawImage(...args) { draws.push(args); } };
  const result = createCanvasBackend(source, { context, images: true, diagnosticSink() {}, required: [{ name: 'ext.morph.image', version: 1 }] });
  assert.equal(result.ok, true);
  const instance = result.instance;
  const image = { width: 4, height: 4 };
  const slot = instance.resourcesFor('art');
  slot.complete(slot.begin('frame'), { kind: 'success', lease: { resource: image, release() {} } });
  assert.equal(instance.render().ok, true);
  assert.equal(draws.length, 9);
  assert.deepEqual(draws[0], [image, 0, 0, 1, 1, 5, 6, 1, 1]);
  assert.deepEqual(draws[4], [image, 1, 1, 2, 2, 6, 7, 38, 18]);
  assert.deepEqual(draws[8], [image, 3, 3, 1, 1, 44, 25, 1, 1]);
  instance.dispose();
});

test('GH-46 AC-10 Canvas clamps oversized nine-slice margins and rejects invalid sizes', () => {
  const source = document();
  source.root.children = [{ id: 'art', kind: 'panel', layout: { x: 0, y: 0, width: 1, height: 1 }, style: { image: 'frame', imageSlice: [3, 2, 3, 2] }, children: [] }];
  const draws = [];
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {}, drawImage(...args) { draws.push(args); } };
  const instance = createCanvasBackend(source, { context, images: true }).instance;
  const slot = instance.resourcesFor('art');
  slot.complete(slot.begin('frame'), { kind: 'success', lease: { resource: { width: 4, height: 4 }, release() {} } });
  assert.equal(instance.render().ok, true);
  assert.equal(draws.length, 4);
  assert.ok(draws.every(args => args[3] > 0 && args[4] > 0 && args[7] > 0 && args[8] > 0));
  const invalid = structuredClone(source);
  invalid.root.children[0].style.imageSlice[0] = 0.5;
  assert.equal(instance.replace(invalid).diagnostic.field, 'style.imageSlice');
  instance.dispose();
});

test('GH-46 AC-10 Canvas reports unprintable text and image host exceptions', () => {
  const unprintable = Object.create(null);
  Object.defineProperty(unprintable, 'message', { get() { throw null; } });
  const context = { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {}, drawImage() { throw unprintable; } };
  const source = document();
  source.root.children = [{ id: 'caption', kind: 'label', text: 'A', layout: { x: 0, y: 0, width: 10, height: 10 }, children: [] }];
  const host = { status() { throw unprintable; }, measure() {}, draw() {} };
  const text = createCanvasBackend(source, { context, text: { host, fontId: 'main' } }).instance;
  assert.equal(text.render().diagnostic.code, 'font-status-failed');
  text.dispose();
  source.root.children = [{ id: 'art', kind: 'panel', layout: { x: 0, y: 0, width: 10, height: 10 }, style: { image: 'image' }, children: [] }];
  const image = createCanvasBackend(source, { context, images: true }).instance;
  const slot = image.resourcesFor('art');
  slot.complete(slot.begin('image'), { kind: 'success', lease: { resource: {}, release() {} } });
  assert.equal(image.render().diagnostic.code, 'render-failed');
  image.dispose();
});

test('GH-46 AC-10 Canvas replacement and disposal report resource cleanup failures', () => {
  for (const operation of ['replace', 'dispose']) {
    const instance = createCanvasBackend(document(), { context: testContext() }).instance;
    const slot = instance.resourcesFor('art');
    let releases = 0;
    slot.complete(slot.begin('art'), { kind: 'success', lease: { resource: {}, release() { releases++; throw null; } } });
    const result = operation === 'replace' ? instance.replace(document()) : instance.dispose();
    assert.equal(result.ok, false);
    assert.equal(result.diagnostic.code, 'resource-release-failed');
    assert.equal(result.diagnostic.field, 'resource');
    assert.match(result.diagnostic.cause, /null/);
    assert.equal(releases, 1);
    if (operation === 'replace') assert.equal(instance.document.name, 'canvas');
    instance.dispose();
  }
});

// GH-46 AC-17: replay the language-neutral runtime capability requirements.
test('GH-46 AC-17 replays the shared versioned capability fixture', () => {
  const fixture = JSON.parse(readFileSync(new URL('../../tests/fixtures/backend-capabilities.json', import.meta.url)));
  let count = 0;
  for (const testCase of fixture) {
    if (testCase.scope !== 'runtime') continue;
    count++;
    const source = testCase.documentInvalid ? null : document();
    const context = testCase.renderAvailable === false ? {} : { save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillRect() {} };
    const result = createCanvasBackend(source, { context, required: testCase.required });
    assert.equal(result.ok, testCase.expected === 'ok', testCase.id);
    if (result.ok) result.instance.dispose();
    else {
      assert.equal(result.diagnostic.code, testCase.expected, testCase.id);
      assert.equal(result.diagnostic.severity, testCase.severity, testCase.id);
      assert.equal(result.diagnostic.field, testCase.field, testCase.id);
      if ('cause' in testCase) assert.equal(result.diagnostic.cause, testCase.cause, testCase.id);
    }
  }
  assert.ok(count >= 20, 'runtime fixture coverage must not be empty');
});

test('GH-46 AC-17 accepts a versioned base render capability', () => {
  const result = createCanvasBackend(document(), { context: testContext(), required: [{ name: 'morph.render', version: 1 }] });
  assert.equal(result.ok, true);
  result.instance.dispose();
});

test('GH-46 AC-17 validates version shape and does not expose arbitrary values', () => {
  const invalidVersions = [undefined, null, '1', 1.5, NaN, Infinity, 2147483648, -2147483649, 1n, Symbol('version')];
  for (const version of invalidVersions) {
    const result = createCanvasBackend(document(), { context: testContext(), required: [{ name: 'morph.render', version }] });
    assert.equal(result.diagnostic.code, 'invalid-capability-version');
    assert.equal(result.diagnostic.cause, 'Invalid capability version.');
  }
  const revoked = Proxy.revocable({ name: 'morph.render', version: 1 }, {});
  revoked.revoke();
  assert.equal(createCanvasBackend(document(), { context: testContext(), required: [revoked.proxy] }).diagnostic.code, 'invalid-capabilities');
  const unprintable = Object.create(null);
  Object.defineProperty(unprintable, 'message', { get() { throw null; } });
  const throwing = { get name() { throw unprintable; } };
  assert.equal(createCanvasBackend(document(), { context: testContext(), required: [throwing] }).diagnostic.cause, 'Unprintable thrown value.');
  const rawName = Object.create(null);
  const invalidName = createCanvasBackend(document(), { context: testContext(), required: [{ name: rawName, version: 1 }] });
  assert.equal(invalidName.diagnostic.code, 'invalid-capability-name');
  assert.equal(invalidName.diagnostic.cause, 'Invalid capability name.');
  for (const field of ['name', 'version']) {
    const capability = { name: 'morph.render', version: 1 };
    Object.defineProperty(capability, field, { get() { throw null; } });
    const result = createCanvasBackend(document(), { context: testContext(), required: [capability] });
    assert.equal(result.diagnostic.code, 'invalid-capabilities');
    assert.equal(result.diagnostic.cause, 'null');
  }
});

test('GH-46 AC-17 text and image extension requirements follow configured services', () => {
  for (const name of ['ext.morph.text', 'ext.morph.image']) {
    const result = createCanvasBackend(document(), { context: testContext(), required: [{ name, version: 1 }] });
    assert.equal(result.diagnostic.code, 'unsupported-capability');
    assert.equal(result.diagnostic.cause, name);
  }
  const host = { status: () => 'ready', measure: () => ({ width: 0, height: 0 }), draw() {} };
  const created = createCanvasBackend(document(), { context: testContext(), images: true, text: { host, fontId: 'test' }, required: [{ name: 'ext.morph.text', version: 1 }, { name: 'ext.morph.image', version: 1 }] });
  assert.equal(created.ok, true);
  created.instance.dispose();
  const incompatible = createCanvasBackend(document(), { context: testContext(), images: true, required: [{ name: 'ext.morph.image', version: 2 }] });
  assert.equal(incompatible.diagnostic.code, 'unsupported-capability-version');
  assert.equal(incompatible.diagnostic.cause, 'ext.morph.image@2');
  assert.equal(createCanvasBackend(document(), { context: null, required: [] }).diagnostic.code, 'invalid-host');
  assert.equal(createCanvasBackend(document(), { context: testContext(), required: ['render'] }).diagnostic.code, 'invalid-capability-name');
});

test('GH-46 AC-17 checks the base renderer and handles throwing host accessors', () => {
  const absent = createCanvasBackend(document(), { context: {}, required: [] });
  assert.equal(absent.diagnostic.code, 'unsupported-capability');
  assert.equal(absent.diagnostic.field, 'capability');
  assert.equal(absent.diagnostic.cause, 'morph.render');
  const context = { get save() { throw null; } };
  const throwing = createCanvasBackend(document(), { context, required: [] });
  assert.equal(throwing.diagnostic.code, 'invalid-host');
  assert.equal(throwing.diagnostic.field, 'context');
  assert.equal(throwing.diagnostic.cause, 'null');
});

test('GH-46 AC-17 context accessors cannot alter required capability evaluation', () => {
  const required = [{ name: 'morph.future', version: 1 }];
  const context = testContext();
  Object.defineProperty(context, 'save', { get() { required.length = 0; return () => {}; } });
  const result = createCanvasBackend(document(), { context, required });
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'unsupported-capability');
  assert.equal(result.diagnostic.cause, 'morph.future');
});

test('GH-46 AC-17 image capability needs a drawing operation', () => {
  const context = testContext();
  delete context.drawImage;
  const result = createCanvasBackend(document(), { context, images: true, required: [{ name: 'ext.morph.image', version: 1 }] });
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'unsupported-capability');
  assert.equal(result.diagnostic.cause, 'ext.morph.image');
});

test('GH-46 AC-17 preserves first-error order when later getters throw', () => {
  const required = [{ name: 'morph.future', version: 1 }, { get name() { throw null; } }];
  const result = createCanvasBackend(document(), { context: testContext(), required });
  assert.equal(result.diagnostic.code, 'unsupported-capability');
  assert.equal(result.diagnostic.cause, 'morph.future');
  const invalid = { name: 'bad', get version() { throw null; } };
  assert.equal(createCanvasBackend(document(), { context: testContext(), required: [invalid] }).diagnostic.code, 'invalid-capability-name');
});

test('GH-46 AC-17 snapshots individual capability values before options getters', () => {
  const requirement = { name: 'morph.render', version: 2 };
  const options = { required: [requirement], get context() { requirement.version = 1; return testContext(); } };
  const result = createCanvasBackend(document(), options);
  assert.equal(result.diagnostic.code, 'unsupported-capability-version');
  assert.equal(result.diagnostic.cause, 'morph.render@2');
});

test('GH-46 AC-17 snapshots requirements before host and document getters', () => {
  for (const source of ['context', 'text', 'document']) {
    const required = [{ name: 'morph.future', version: 1 }];
    const options = { context: testContext(), required };
    const candidate = document();
    if (source === 'context') Object.defineProperty(options, 'context', { get() { required.length = 0; return testContext(); } });
    if (source === 'text') options.text = { get host() { required.length = 0; return { status: () => 'ready', measure: () => ({ width: 0, height: 0 }), draw() {} }; }, fontId: 'test' };
    if (source === 'document') Object.defineProperty(candidate, 'name', { enumerable: true, get() { required.length = 0; return 'canvas'; } });
    const result = createCanvasBackend(candidate, options);
    assert.equal(result.ok, false, source);
    assert.equal(result.diagnostic.code, 'unsupported-capability', source);
    assert.equal(result.diagnostic.cause, 'morph.future', source);
  }
});

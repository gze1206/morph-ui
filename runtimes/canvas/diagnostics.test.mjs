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

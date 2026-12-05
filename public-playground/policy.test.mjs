import assert from 'node:assert/strict';
import test from 'node:test';

import { publicAssets, resolvePublicAsset } from './asset-policy.mjs';
import { fitsUtf8, outputBytes, readWorkerReply, sourceBytes, validatePreview } from './limits.mjs';
import { compileDsl } from '../public-dsl/compiler.mjs';

test('GH-6 AC-3 resolves only exact registered image references', () => {
  for (const path of publicAssets) {
    assert.equal(resolvePublicAsset('../' + path), new URL('../' + path, import.meta.url).href);
  }
  for (const reference of [
    'gold', '../games/assets/ui/gold.png?version=1',
    '../games/assets/ui/./gold.png', '../games/assets/ui/unknown.png',
    'https://example.invalid/gold.png', 'data:image/png;base64,', undefined,
  ]) {
    assert.equal(resolvePublicAsset(reference), null);
  }
});

test('GH-6 AC-3 checks Worker envelopes and preview image fallback before rendering', () => {
  const result = compileDsl('ui test 64 64 { panel { size 64 64; image "gold"; bindImage "item"; } }');
  assert.ok(result.ok);
  const json = JSON.stringify(result.document);
  const reply = readWorkerReply({ ok: true, json });
  assert.deepEqual(reply.document, result.document);
  const registered = '../games/assets/items/ring.png';
  assert.doesNotThrow(() => validatePreview(reply.document, { item: registered }));
  assert.doesNotThrow(() => validatePreview(reply.document, {}));
  assert.throws(() => validatePreview(reply.document, { item: 'unknown' }), /asset-limit/);
  reply.document.root.style.image = 'unknown';
  assert.throws(() => validatePreview(reply.document, { item: registered }), /asset-limit/);
  assert.throws(() => readWorkerReply({ ok: true, json: 'a'.repeat(outputBytes + 1) }), /worker-response/);
  assert.throws(() => readWorkerReply({ ok: false, diagnostics: [] }), /worker-response/);
  assert.ok(fitsUtf8('가'.repeat(21845) + 'a', sourceBytes));
  assert.ok(!fitsUtf8('가'.repeat(21845) + 'aa', sourceBytes));
});

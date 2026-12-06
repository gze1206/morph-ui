import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createCanvasBackend } from './backend.mjs';

const document = () => ({
  version: 1, name: 'canvas', viewport: { width: 100, height: 80 },
  root: { id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, children: [] },
});

test('GH-46 AC-10 Canvas lifecycle rejects invalid creation and replacement', () => {
  const unsupported = createCanvasBackend({ ...document(), version: 99 }, { context: {} });
  assert.equal(unsupported.ok, false);
  assert.deepEqual(unsupported.diagnostic, { code: 'unsupported-version', severity: 'error', nodeId: null, field: 'version', cause: '99' });
  const missing = createCanvasBackend(document(), { context: {}, required: ['unknown'] });
  assert.equal(missing.ok, false);
  assert.equal(missing.diagnostic.code, 'unsupported-capability');
  assert.equal(missing.diagnostic.field, 'capability');
  const initial = document();
  const result = createCanvasBackend(initial, { context: {} });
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

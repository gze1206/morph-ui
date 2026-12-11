import test from 'node:test';
import assert from 'node:assert/strict';
import {trackAssetLoads} from './gh51-asset-tracker.js';

// GH-51 AC-2: fallback loads must finish before the first frame can be measured.
test('asset tracker waits for fallback started by a failed request', async () => {
  class Loader { load(path, done, _progress, failed) { setTimeout(() => path === 'missing' ? failed(new Error('missing')) : done(path), 5); } }
  const original = Loader.prototype.load;
  const tracker = trackAssetLoads(Loader.prototype, 200);
  const loader = new Loader();
  let loaded = false;
  try {
    loader.load('missing', () => {}, undefined, () => loader.load('fallback', () => { loaded = true; }));
    const result = await tracker.wait();
    assert.equal(loaded, true);
    assert.equal(result.pending, 0);
    assert.equal(result.failures, 1);
    assert.deepEqual(result.outcomes, [{url: 'missing', status: 'failed'}, {url: 'fallback', status: 'loaded'}]);
  } finally { tracker.restore(); }
  assert.equal(Loader.prototype.load, original);
});

test('GH-51 AC-2: unresolved asset load fails within the configured timeout', async () => {
  class Loader { load() {} }
  const original = Loader.prototype.load;
  const tracker = trackAssetLoads(Loader.prototype, 15);
  try {
    assert.throws(() => trackAssetLoads(Loader.prototype, 15), /already active/);
    new Loader().load('never');
    await assert.rejects(tracker.wait(), /asset.*timeout/i);
  } finally { tracker.restore(); }
  assert.equal(Loader.prototype.load, original);
});

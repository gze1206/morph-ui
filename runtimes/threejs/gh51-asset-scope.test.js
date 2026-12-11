import test from 'node:test';
import assert from 'node:assert/strict';
import {assetBaseForWorkload, createAssetScope} from './gh51-asset-scope.js';

// GH-51 AC-2: fixture asset bases resolve the same files as the shared replay.
test('asset bases resolve inventory and replacement fixtures', () => {
  const origin = 'http://localhost/';
  assert.equal(new URL('ui/button.png', new URL(assetBaseForWorkload('replacement'), origin)).pathname, '/games/assets/ui/button.png');
  assert.equal(new URL('../games/assets/items/sword.png', new URL(assetBaseForWorkload('inventory-24'), origin)).pathname, '/games/assets/items/sword.png');
});

test('GH-51 AC-2: asset failures are scoped and unmatched failures remain unexpected', async () => {
  const outcomes = [], diagnostics = [];
  const tracker = {snapshot: () => ({pending: 0, outcomes: [...outcomes]}), wait: async () => ({pending: 0, outcomes: [...outcomes]})};
  const wait = createAssetScope(tracker, diagnostics, [{id: 'missing', url: '/missing.png'}]);
  outcomes.push({url: '/missing.png', status: 'failed'});
  diagnostics.push({id: 'missing', url: '/missing.png'});
  const first = await wait();
  assert.equal(first.failures, 1);
  assert.equal(first.unexpectedFailures, 0);
  outcomes.push({url: '/button.png', status: 'loaded'});
  const second = await wait();
  assert.equal(second.failures, 0);
  assert.equal(second.unexpectedFailures, 0);
  assert.deepEqual(second.diagnostics, []);
  outcomes.push({url: '/missing.png', status: 'failed'}, {url: '/missing.png', status: 'failed'});
  diagnostics.push({id: 'missing', url: '/missing.png'});
  const third = await wait();
  assert.equal(third.failures, 2);
  assert.equal(third.unexpectedFailures, 1);
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {collectThreeWorkloads} from './gh51-collector.js';

// GH-51 AC-2: records real workload operations separately, including invalid replacement.
test('collector records inventory, HUD replay and replacement operations', async () => {
  const calls = [];
  const makeHost = initial => ({
    prepare(doc) { calls.push(['prepare', doc.id, initial]); },
    async waitForAssets() { await Promise.resolve(); calls.push(['assets-settled']); return {pending: 0, failures: 0}; },
    draw() { calls.push(['draw']); },
    counts() { return {nodes: 4, draws: 2}; },
    update(patch) { calls.push(['update', patch.hp]); },
    replace(doc) { calls.push(['replace', doc.id]); return doc.id === 'invalid' ? {accepted: false, reason: 'invalid'} : {accepted: true}; },
    dispose() { calls.push(['dispose']); },
  });
  let tick = 0;
  const docs = {inventory24: {id: '24'}, inventory100: {id: '100'}, hud: {id: 'hud'}, before: {id: 'before'}, after: {id: 'after'}, invalid: {id: 'invalid'}};
  const report = await collectThreeWorkloads({docs, initialStates: {inventory24: {sortLabel: 'Name'}, inventory100: {sortLabel: 'Quantity'}}, timerResolutionMs: 2, hudPatches: [{hp: 75}, {hp: 30}], makeHost, now: () => ++tick});
  assert.deepEqual(report.map(x => x.workload), ['inventory-24', 'inventory-100', 'hud-update', 'hud-update', 'replace-valid', 'replace-invalid']);
  assert.deepEqual(report.slice(2, 4).map(x => x.metrics['update-cpu-ms']), [1, 1]);
  assert.equal(report[2].belowTimerResolution['update-cpu-ms'], true);
  assert.deepEqual(calls[0], ['prepare', '24', {sortLabel: 'Name'}]);
  assert.deepEqual(calls.find(x => x[1] === '100'), ['prepare', '100', {sortLabel: 'Quantity'}]);
  assert.equal(report.at(-1).accepted, false);
  assert.equal(report.at(-1).metrics['frame-ms'], null);
  assert.equal(report.at(-1).missing['frame-ms'], 'not-applicable');
  assert.equal(report.at(-2).accepted, true);
  assert.equal(calls.filter(x => x[0] === 'dispose').length, 4);
  assert.deepEqual(calls.filter(x => x[0] === 'update').map(x => x[1]), [75, 30]);
  for (const [index, call] of calls.entries()) if (call[0] === 'draw') assert.equal(calls[index - 1][0], 'assets-settled');
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {compareHudGroups} from './gh51-hud-compare.js';

const frames = ['a', 'b', 'c'].map(x => x.repeat(64));
const record = group => ({group, sourceCommit: 'c'.repeat(40), sourceClean: true, artifactSha256: 'd'.repeat(64),
  fixtureSha256: 'e'.repeat(64), replaySha256: 'f'.repeat(64),
  flattenStaticWrappers: group === 'manual-optimized' ? null : group === 'pass-on',
  frames: frames.map((sha256, index) => ({step: index === 0 ? 'first-display' : index * 2 - 2, sha256, hasPixels: true})),
  events: [{point: [1700, 956], observed: [{id: 'hud/i0/ninventory', event: 'toggleInventory'}]}, {point: [1700, 956], observed: []}],
  replayPass: true, prepareStart: 'object-build', assets: {expected: 6, loaded: 6, failed: 0},
  metrics: group === 'manual-optimized' ? {'prepare-ms': 1} : {'prepare-ms': 1, 'read-ms': 0.5, 'parse-ms': 0.1},
  notApplicable: group === 'manual-optimized' ? {'read-ms': 'manual path has no UIL input', 'parse-ms': 'manual path has no UIL input'} : {},
  updates: [{step: 0, metrics: {'update-cpu-ms': 0.1, 'frame-ms': 1}}, {step: 2, metrics: {'update-cpu-ms': 0.1, 'frame-ms': 1}}],
  unverified: ['focus']});

// GH-51 AC-3 AC-4 AC-9: the HUD groups use the same assets, initial state, replay, frames and completion condition.
test('GH-51 AC-3: HUD comparison checks frames per step, replay, assets and input cost', () => {
  const groups = ['pass-off', 'pass-on', 'manual-optimized'].map(record);
  const result = compareHudGroups(groups);
  assert.deepEqual(result.checks, {provenance: true, frames: true, events: true, replay: true, assets: true, intervals: true, inputCost: true});
  assert.equal(result.status, 'defer');
  assert.deepEqual(result.unverified, ['focus']);
  assert.deepEqual(result.inputCosts['manual-optimized'], {'read-ms': null, 'parse-ms': null, 'prepare-with-input-ms': 1, notApplicable: ['read-ms', 'parse-ms']});
  assert.throws(() => compareHudGroups(groups.slice(1)), /three groups/);
});

test('GH-51 AC-3: HUD comparison fails on a differing frame, a missing step, an asset failure or a failed replay', () => {
  const cases = [
    groups => { groups[2].frames[2].sha256 = '0'.repeat(64); },
    groups => { groups[2].frames.pop(); },
    groups => { groups[1].frames[0].hasPixels = false; },
    groups => { groups[2].assets = {expected: 6, loaded: 5, failed: 1}; },
    groups => { groups[0].replayPass = false; },
    groups => { groups[2].events = groups[2].events.slice(1); },
    groups => { groups[2].prepareStart = 'fixture-read'; },
    groups => { groups[2].flattenStaticWrappers = false; },
    groups => { groups[2].notApplicable = {}; },
  ];
  for (const [index, change] of cases.entries()) {
    const groups = ['pass-off', 'pass-on', 'manual-optimized'].map(record);
    change(groups);
    assert.equal(compareHudGroups(groups).status, 'fail', `case ${index}`);
  }
});

// GH-51 AC-3: inventory 100 loads one intentionally missing icon; the same expected failure in every group is not an error.
test('GH-51 AC-3: inventory comparison accepts the same expected image failure in every group', async () => {
  const {compareInventoryGroups} = await import('./gh51-hud-compare.js');
  const inventory = group => ({...record(group), workload: 'inventory-100', frames: [{step: 'first-display', sha256: 'a'.repeat(64), hasPixels: true}],
    events: [{point: [415, 292], observed: [{id: 'slot', event: 'inventory.select.0'}]}, {point: [415, 656], observed: []}],
    assets: {expected: 2, loaded: 1, failed: 1, expectedFailed: 1, failedPaths: ['/m.png'], expectedFailedPaths: ['/m.png']}});
  const groups = ['pass-off', 'pass-on', 'manual-optimized'].map(inventory);
  assert.equal(compareInventoryGroups(groups).checks.assets, true);
  groups[2].assets = {expected: 2, loaded: 0, failed: 2, expectedFailed: 1, failedPaths: ['/m.png', '/n.png'], expectedFailedPaths: ['/m.png']};
  assert.equal(compareInventoryGroups(groups).checks.assets, false);
  groups[2].assets = {expected: 2, loaded: 1, failed: 1, expectedFailed: 0};
  assert.equal(compareInventoryGroups(groups).checks.assets, false);
  groups[2].assets = {expected: 2, loaded: 1, failed: 1, expectedFailed: 1, failedPaths: ['/m.png'], expectedFailedPaths: ['/m.png']};
  groups[2].workload = 'inventory-24';
  assert.equal(compareInventoryGroups(groups).status, 'fail');
});

// Review round 1: an intended missing image that loads and another image that fails keep the same failure count.
test('GH-51 AC-3: inventory comparison matches failed image paths, not only their count', async () => {
  const {compareInventoryGroups} = await import('./gh51-hud-compare.js');
  const missing = '/games/assets/icons/missing.png';
  const inventory = group => ({...record(group), workload: 'inventory-100', frames: [{step: 'first-display', sha256: 'a'.repeat(64), hasPixels: true}],
    events: [{point: [415, 292], observed: [{id: 'slot', event: 'inventory.select.0'}]}, {point: [415, 656], observed: []}],
    assets: {expected: 2, loaded: 1, failed: 1, expectedFailed: 1, failedPaths: [missing], expectedFailedPaths: [missing]}});
  const groups = ['pass-off', 'pass-on', 'manual-optimized'].map(inventory);
  assert.equal(compareInventoryGroups(groups).checks.assets, true);
  groups[1].assets = {...groups[1].assets, failedPaths: ['/games/assets/ui/panel-frame-small.png']};
  assert.equal(compareInventoryGroups(groups).checks.assets, false, 'a different image failed');
  groups[1].assets = {...groups[1].assets, failedPaths: [missing], expectedFailedPaths: ['/games/assets/icons/other.png']};
  assert.equal(compareInventoryGroups(groups).checks.assets, false, 'groups expect different failures');
  groups[1].assets = {expected: 2, loaded: 1, failed: 1, expectedFailed: 1};
  assert.equal(compareInventoryGroups(groups).checks.assets, false, 'failed paths are not recorded');
});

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

import test from 'node:test';
import assert from 'node:assert/strict';
import {compareWrapperGroups} from './gh51-wrapper-compare.js';
import {gh51CrossGroupWrapperItems as crossGroup, passingWrapperRecord} from '../../tests/gh-51-wrapper-record.mjs';

// GH-51 AC-3 AC-4 AC-9: compare three separately collected observations without claiming unverified semantics.
test('wrapper comparison rejects differences and defers unchecked semantics', () => {
  const record = group => ({group, sourceCommit: 'c'.repeat(40), sourceClean: true, artifactSha256: 'd'.repeat(64),
    fixtureSha256: 'e'.repeat(64), replaySha256: 'f'.repeat(64),
    flattenStaticWrappers: group === 'manual-optimized' ? null : group === 'pass-on',
    frameSha256: 'a'.repeat(64), hasPixels: true, replayPass: true, events: [{id: 'lower', event: 'click'}], visibleAfterHide: false, prepareStart: 'object-build',
    metrics: group === 'manual-optimized' ? {} : {'read-ms': 1, 'parse-ms': 1},
    notApplicable: group === 'manual-optimized' ? {'read-ms': 'no input', 'parse-ms': 'no input'} : {},
    logical: {initial: [{id: 'lower', order: 0, rect: [0, 0, 1, 1], visible: true, color: 'ff0000', opacity: 1}], hidden: [{id: 'lower', order: 0, rect: [0, 0, 1, 1], visible: false, color: 'ff0000', opacity: 1}]}, unverified: ['logical-node-identity', 'focus', 'asset-fallback', ...crossGroup]});
  const groups = ['pass-off', 'pass-on', 'manual-optimized'].map(record);
  assert.equal(compareWrapperGroups(groups).status, 'defer');
  assert.equal(compareWrapperGroups(groups).checks.frame, true);
  assert.equal(compareWrapperGroups(groups).checks.events, true);
  assert.equal(compareWrapperGroups(groups).checks.provenance, true);
  assert.deepEqual(compareWrapperGroups(groups).unverified, ['asset-fallback', 'focus', 'logical-node-identity', ...crossGroup].sort());
  groups[2].frameSha256 = 'b'.repeat(64);
  assert.equal(compareWrapperGroups(groups).status, 'fail');
  groups[2].frameSha256 = groups[0].frameSha256;
  groups[2].replayPass = false;
  assert.equal(compareWrapperGroups(groups).status, 'fail');
  delete groups[2].replayPass;
  assert.equal(compareWrapperGroups(groups).status, 'fail');
  groups[2].replayPass = true;
  groups[2].fixtureSha256 = '0'.repeat(64);
  assert.equal(compareWrapperGroups(groups).status, 'fail');
  groups[2].fixtureSha256 = groups[0].fixtureSha256;
  groups[1].flattenStaticWrappers = false;
  assert.equal(compareWrapperGroups(groups).status, 'fail');
  groups[1].flattenStaticWrappers = true;
  for (const [key, value] of [['sourceCommit', '0'.repeat(40)], ['artifactSha256', '0'.repeat(64)], ['replaySha256', '0'.repeat(64)], ['sourceClean', false]]) {
    const old = groups[2][key];
    groups[2][key] = value;
    assert.equal(compareWrapperGroups(groups).status, 'fail', key);
    groups[2][key] = old;
  }
  assert.throws(() => compareWrapperGroups(groups.slice(0, 2)), /three groups/);
});

test('GH-51 AC-9: wrapper comparison rejects groups whose prepare-ms starts differ', () => {
  const record = group => ({group, sourceCommit: 'c'.repeat(40), sourceClean: true, artifactSha256: 'd'.repeat(64),
    fixtureSha256: 'e'.repeat(64), replaySha256: 'f'.repeat(64),
    flattenStaticWrappers: group === 'manual-optimized' ? null : group === 'pass-on',
    frameSha256: 'a'.repeat(64), hasPixels: true, replayPass: true, events: [{id: 'lower', event: 'click'}], visibleAfterHide: false,
    prepareStart: 'object-build', unverified: ['focus']});
  const groups = ['pass-off', 'pass-on', 'manual-optimized'].map(record);
  assert.equal(compareWrapperGroups(groups).checks.intervals, true);
  groups[0].prepareStart = 'fixture-read';
  assert.equal(compareWrapperGroups(groups).checks.intervals, false);
  assert.equal(compareWrapperGroups(groups).status, 'fail');
  delete groups[0].prepareStart;
  assert.equal(compareWrapperGroups(groups).checks.intervals, false);
});

test('GH-51 AC-3: MorphUI groups report input read and parse; the manual group excludes them with a reason', () => {
  const record = group => ({group, sourceCommit: 'c'.repeat(40), sourceClean: true, artifactSha256: 'd'.repeat(64),
    fixtureSha256: 'e'.repeat(64), replaySha256: 'f'.repeat(64),
    flattenStaticWrappers: group === 'manual-optimized' ? null : group === 'pass-on',
    frameSha256: 'a'.repeat(64), hasPixels: true, replayPass: true, events: [{id: 'lower', event: 'click'}], visibleAfterHide: false, prepareStart: 'object-build',
    metrics: group === 'manual-optimized' ? {'prepare-ms': 1} : {'prepare-ms': 1, 'read-ms': 0.5, 'parse-ms': 0.1},
    notApplicable: group === 'manual-optimized' ? {'read-ms': 'manual path has no UIL input', 'parse-ms': 'manual path has no UIL input'} : {},
    unverified: ['focus']});
  const groups = ['pass-off', 'pass-on', 'manual-optimized'].map(record);
  const result = compareWrapperGroups(groups);
  assert.equal(result.checks.inputCost, true);
  // Reading is excluded from the compared interval; the MorphUI groups' read and parse are side costs reported with the result.
  assert.deepEqual(result.inputCosts, {
    'pass-off': {'read-ms': 0.5, 'parse-ms': 0.1, 'prepare-with-input-ms': 1.6},
    'pass-on': {'read-ms': 0.5, 'parse-ms': 0.1, 'prepare-with-input-ms': 1.6},
    'manual-optimized': {'read-ms': null, 'parse-ms': null, 'prepare-with-input-ms': 1, notApplicable: ['read-ms', 'parse-ms']}});
  groups[2].notApplicable = {};
  assert.equal(compareWrapperGroups(groups).checks.inputCost, false);
  // Not applicable is not a missing sample.
  groups[2].missing = {'read-ms': 'manual path has no UIL input', 'parse-ms': 'manual path has no UIL input'};
  assert.equal(compareWrapperGroups(groups).checks.inputCost, false);
  delete groups[2].missing;
  groups[2].notApplicable = record('manual-optimized').notApplicable;
  groups[1].metrics['read-ms'] = -0.1;
  assert.equal(compareWrapperGroups(groups).checks.inputCost, false);
  groups[1].metrics['read-ms'] = 0.5;
  delete groups[0].metrics['read-ms'];
  assert.equal(compareWrapperGroups(groups).checks.inputCost, false);
  assert.equal(compareWrapperGroups(groups).status, 'fail');
});

// GH-51 AC-6 AC-9 AC-16: the wrapper identity, sibling order, geometry and clip are confirmed only by comparing pass-off with
// pass-on. Each collector lists them as unverified; the comparison clears them only when its wrapper check passes.
// Host focus pass-through, focus applicability and assets are each checked when recorded; an item no group recorded is
// null (not checked), never true.
test('GH-51 AC-9: the comparison clears the cross-group wrapper items only when it checks them', () => {
  const groups = () => ['pass-off', 'pass-on', 'manual-optimized'].map(passingWrapperRecord);
  const passed = compareWrapperGroups(groups());
  assert.deepEqual([passed.checks.wrappers, passed.checks.focus, passed.checks.hostFocus, passed.checks.assets, passed.status], [true, true, true, true, 'pass']);
  assert.deepEqual(passed.unverified, []);
  const cases = [
    x => { x[1].logical.wrappers.initial[0].rect = [3, 4, 34, 34]; },
    x => { x[1].logical.wrappers.hidden = x[1].logical.wrappers.initial; x[0].logical.wrappers.hidden = x[0].logical.wrappers.initial; },
    x => { x[2].featureDifferences = []; },
    x => { x[2].featureDifferences = [{feature: 'non-drawn-wrapper-lookup', status: 'failed'}]; },
    x => { x[2].featureDifferences = ['non-drawn-wrapper-lookup']; },
    x => { x[0].featureDifferences = [{feature: 'non-drawn-wrapper-lookup', status: 'unsupported'}]; },
    x => { x[2].logical.wrappers = x[0].logical.wrappers; },
    x => { x[0].hostFocus.forward = 'gh51-canvas-slot'; },
    x => { x[1].hostFocus.backward = 'gh51-after'; },
    x => { x[2].hostFocus = {...x[2].hostFocus, canvasAttached: false}; },
    x => { x[0].hostFocus = {error: 'probe-failed'}; },
    x => { delete x[1].hostFocus; },
    x => { delete x[1].notApplicable.focus; },
    x => { x[1].assets.references = ['games/assets/ui/gold.png']; },
    x => { delete x[1].notApplicable['asset-fallback']; },
  ];
  for (const [index, change] of cases.entries()) {
    const changed = groups();
    change(changed);
    const result = compareWrapperGroups(changed);
    assert.equal(result.status, 'fail', String(index));
  }
  // A failed wrapper check leaves the wrapper items unverified.
  const moved = groups();
  moved[1].logical.wrappers.initial[0].rect = [3, 4, 34, 34];
  assert.deepEqual(compareWrapperGroups(moved).unverified, crossGroup.toSorted());
  // Nothing recorded: every item must be listed as unverified, its check is null, and the comparison defers.
  const bare = groups().map(x => { const {assets, featureDifferences, hostFocus, ...rest} = x;
    return {...rest, logical: {initial: x.logical.initial, hidden: x.logical.hidden},
      notApplicable: Object.fromEntries(Object.entries(x.notApplicable).filter(([k]) => k !== 'asset-fallback' && k !== 'focus'))}; });
  assert.equal(compareWrapperGroups(bare).status, 'fail');
  for (const x of bare) x.unverified = [...crossGroup, 'asset-fallback', 'focus'];
  const deferred = compareWrapperGroups(bare);
  assert.deepEqual([deferred.checks.wrappers, deferred.checks.focus, deferred.checks.hostFocus, deferred.checks.assets, deferred.status], [null, null, null, null, 'defer']);
  assert.deepEqual(deferred.unverified, [...crossGroup, 'asset-fallback', 'focus'].sort());
  // Without the runner's probe the host focus is not checked, and the comparison defers.
  const unprobed = groups().map(({hostFocus, ...rest}) => rest);
  assert.deepEqual([compareWrapperGroups(unprobed).checks.hostFocus, compareWrapperGroups(unprobed).status], [null, 'defer']);
});

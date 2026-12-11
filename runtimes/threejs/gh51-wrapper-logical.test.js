import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {buildUil} from './builder.js';
import {Group} from './vendor/three.module.min.js';
import {buildManualWrappers} from './benchmark-manual.js';
import {assetReferences, logicalSnapshot, wrapperCollectorStatus, wrapperSnapshot} from './gh51-wrapper-logical.js';
import {gh51CrossGroupWrapperItems as crossGroup} from '../../tests/gh-51-wrapper-record.mjs';
import {compareWrapperGroups} from './gh51-wrapper-compare.js';

// Button labels draw through a 2D canvas; a stub keeps the builder runnable without a browser.
function withCanvasStub(action) {
  const previous = globalThis.document;
  const context = {save() {}, restore() {}, clearRect() {}, beginPath() {}, rect() {}, clip() {}, fillText() {}, measureText: () => ({width: 0})};
  globalThis.document = {createElement: () => ({width: 1, height: 1, getContext: () => context})};
  try { return action(); } finally { globalThis.document = previous; }
}

const doc = () => JSON.parse(readFileSync(new URL('../../tests/fixtures/phase2/wrappers.json', import.meta.url), 'utf8'));

// GH-51 AC-9: the three wrapper groups expose the same drawn nodes, order, clipped geometry and visibility.
test('GH-51 AC-9: wrapper groups share drawn node identity, order, clipped geometry and visibility', () => {
  const groups = withCanvasStub(() => [buildUil(doc(), {state: {open: true}}), buildUil(doc(), {state: {open: true}, flattenStaticWrappers: true}), buildManualWrappers()]);
  try {
    const initial = groups.map(ui => logicalSnapshot(ui.root));
    assert.deepEqual(initial[0].map(x => x.id), ['example/outer/inner/lower', 'example/outer/inner/upper']);
    assert.deepEqual(initial[0].map(x => x.rect), [[5.25, 9, 29.25, 29], [13.25, 11, 33, 31]]);
    assert.deepEqual(initial[0].map(x => x.visible), [true, true]);
    assert.deepEqual(initial[1], initial[0]);
    assert.deepEqual(initial[2], initial[0]);
    groups[0].updateState({open: false}, ['open']);
    groups[1].updateState({open: false}, ['open']);
    groups[2].updateState({open: false});
    const hidden = groups.map(ui => logicalSnapshot(ui.root));
    assert.deepEqual(hidden[0].map(x => x.visible), [false, false]);
    assert.deepEqual(hidden[1], hidden[0]);
    assert.deepEqual(hidden[2], hidden[0]);
  } finally { for (const ui of groups) ui.dispose(); }
});

test('GH-51 AC-9: a shifted manual rectangle changes the logical snapshot', () => {
  const ui = buildManualWrappers();
  try {
    const before = logicalSnapshot(ui.root);
    ui.root.children[1].position.x += 1;
    assert.notDeepEqual(logicalSnapshot(ui.root), before);
  } finally { ui.dispose(); }
});

test('GH-51 AC-9: wrapper comparison fails on a logical snapshot difference', () => {
  const logical = {initial: [{id: 'a', order: 0, rect: [0, 0, 1, 1], visible: true, color: 'ff0000', opacity: 1}], hidden: [{id: 'a', order: 0, rect: [0, 0, 1, 1], visible: false, color: 'ff0000', opacity: 1}]};
  const record = group => ({group, sourceCommit: 'c'.repeat(40), sourceClean: true, artifactSha256: 'd'.repeat(64),
    fixtureSha256: 'e'.repeat(64), replaySha256: 'f'.repeat(64),
    flattenStaticWrappers: group === 'manual-optimized' ? null : group === 'pass-on',
    frameSha256: 'a'.repeat(64), hasPixels: true, replayPass: true, events: [{id: 'a', event: 'click'}], visibleAfterHide: false,
    logical: structuredClone(logical), unverified: ['focus']});
  const groups = ['pass-off', 'pass-on', 'manual-optimized'].map(record);
  assert.equal(compareWrapperGroups(groups).checks.logical, true);
  groups[2].logical.initial[0].rect = [0, 0, 2, 1];
  assert.equal(compareWrapperGroups(groups).checks.logical, false);
  assert.equal(compareWrapperGroups(groups).status, 'fail');
  groups[2].logical = undefined;
  assert.equal(compareWrapperGroups(groups).checks.logical, false);
});

test('GH-51 AC-9: wrapper comparison requires the hidden snapshot to keep every drawn node hidden', () => {
  const node = visible => ({id: 'a', order: 0, rect: [0, 0, 1, 1], visible, color: 'ff0000', opacity: 1});
  const record = (group, hidden) => ({group, sourceCommit: 'c'.repeat(40), sourceClean: true, artifactSha256: 'd'.repeat(64),
    fixtureSha256: 'e'.repeat(64), replaySha256: 'f'.repeat(64),
    flattenStaticWrappers: group === 'manual-optimized' ? null : group === 'pass-on',
    frameSha256: 'a'.repeat(64), hasPixels: true, replayPass: true, events: [{id: 'a', event: 'click'}], visibleAfterHide: false,
    logical: {initial: [node(true)], hidden}, unverified: ['focus']});
  const groups = hidden => ['pass-off', 'pass-on', 'manual-optimized'].map(group => record(group, hidden));
  assert.equal(compareWrapperGroups(groups([node(false)])).checks.logical, true);
  assert.equal(compareWrapperGroups(groups([])).checks.logical, false);
  assert.equal(compareWrapperGroups(groups([node(true)])).checks.logical, false);
});

test('GH-51 AC-9: logical snapshot rejects nested tagged meshes and tied render orders', () => {
  const ui = buildManualWrappers();
  try {
    ui.root.children[1].renderOrder = ui.root.children[0].renderOrder;
    assert.throws(() => logicalSnapshot(ui.root), /render order/);
    ui.root.children[1].renderOrder = 1;
    const holder = new Group();
    holder.add(ui.root.children[1]);
    ui.root.add(holder);
    assert.throws(() => logicalSnapshot(ui.root), /direct child/);
    ui.root.add(holder.children[0]);
    ui.root.remove(holder);
  } finally { ui.dispose(); }
});

// GH-51 AC-9: every UIL node, drawn or not, looked up by ID in the two MorphUI groups. Static wrappers that pass-on
// folds are materialized on lookup and must keep their identity, paint slot, geometry, clip and visibility.
test('GH-51 AC-9: pass-off and pass-on keep every wrapper identity, order, geometry, clip and visibility', () => {
  const [off, on] = withCanvasStub(() => [buildUil(doc(), {state: {open: true}}), buildUil(doc(), {state: {open: true}, flattenStaticWrappers: true})]);
  try {
    const initial = [off, on].map(ui => wrapperSnapshot(ui, doc()));
    assert.deepEqual(initial[0].map(x => x.id), ['example', 'example/outer', 'example/outer/inner', 'example/outer/inner/lower', 'example/outer/inner/upper']);
    assert.deepEqual(initial[0].map(x => x.parent), [null, 'example', 'example/outer', 'example/outer/inner', 'example/outer/inner']);
    assert.ok(initial[0].every((x, i, all) => i === 0 || x.order > all[i - 1].order));
    assert.deepEqual(initial[0][1].rect, [2.5, 9, 3.5, 10]);
    assert.deepEqual(initial[0][3].clip, [3, 4, 33, 34]);
    assert.equal(initial[0][0].clip, null);
    assert.deepEqual(initial[1], initial[0]);
    for (const ui of [off, on]) ui.updateState({open: false}, ['open']);
    const hidden = [off, on].map(ui => wrapperSnapshot(ui, doc()));
    assert.ok(hidden[0].every(x => x.visible === false));
    assert.deepEqual(hidden[1], hidden[0]);
  } finally { off.dispose(); on.dispose(); }
  // A moved wrapper changes the snapshot.
  const moved = doc();
  moved.root.children[0].layout.x += 1;
  const [a, b] = withCanvasStub(() => [buildUil(doc(), {state: {open: true}}), buildUil(moved, {state: {open: true}, flattenStaticWrappers: true})]);
  try { assert.notDeepEqual(wrapperSnapshot(b, moved)[1], wrapperSnapshot(a, doc())[1]); } finally { a.dispose(); b.dispose(); }
  // The manual group offers no UIL lookup: that is a recorded feature difference, not a snapshot.
  const manual = buildManualWrappers();
  try { assert.equal(wrapperSnapshot(manual, doc()), null); } finally { manual.dispose(); }
});

// GH-51 AC-9: asset and fallback comparison applies only to documents that reference images.
test('GH-51 AC-9: the wrapper fixture references no assets; the HUD fixture does', () => {
  assert.deepEqual(assetReferences(doc()), []);
  const hud = JSON.parse(readFileSync(new URL('../../tests/fixtures/uil-v1/hud.json', import.meta.url), 'utf8'));
  assert.ok(assetReferences(hud).length > 0);
  // A binding that names an image is a reference too.
  assert.deepEqual(assetReferences({root: {id: 'r', children: [{id: 'r/icon', bind: {image: 'icon'}}]}}), ['bind:icon']);
});

// GH-51 AC-6 AC-9 AC-16: one collector cannot confirm what only a comparison between groups shows, so it lists the wrapper
// items as unverified and is not ready on its own. Focus is not on the measured path (the collector installs the tree into
// the scene directly, without mountUil input and focus wiring). The manual group records its missing lookup as unsupported.
test('GH-51 AC-16: a wrapper collector alone leaves the cross-group items unverified and is not ready', () => {
  for (const group of ['pass-off', 'pass-on', 'manual-optimized']) {
    const status = wrapperCollectorStatus(group, []);
    assert.deepEqual(status.unverified, crossGroup, group);
    assert.equal(status.measurementReady, false, group);
    assert.equal(typeof status.notApplicable.focus, 'string', group);
    assert.equal(typeof status.notApplicable['asset-fallback'], 'string', group);
    assert.deepEqual(status.featureDifferences, group === 'manual-optimized' ? [{feature: 'non-drawn-wrapper-lookup', status: 'unsupported'}] : [], group);
  }
  const withImage = wrapperCollectorStatus('pass-off', ['bind:icon']);
  assert.deepEqual(withImage.unverified, [...crossGroup, 'asset-fallback']);
  assert.equal(withImage.notApplicable['asset-fallback'], undefined);
  assert.throws(() => wrapperCollectorStatus('other', []), /group/);
});

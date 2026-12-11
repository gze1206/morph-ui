import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {buildUil} from './builder.js';
import {Group} from './vendor/three.module.min.js';
import {buildManualWrappers} from './benchmark-manual.js';
import {logicalSnapshot} from './gh51-wrapper-logical.js';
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

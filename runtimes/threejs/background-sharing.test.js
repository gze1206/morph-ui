import test from 'node:test';
import assert from 'node:assert/strict';
import * as bindings from './bindings.js';

test('GH-29 AC-1: immutable colors share only identical values within a pool', () => {
  assert.equal(typeof bindings.createBackgroundPool, 'function');
  const pool = bindings.createBackgroundPool();
  const a = pool('#12345680');
  assert.strictEqual(a, pool('#12345680'));
  assert.notStrictEqual(a, pool('#123456ff'));
  assert.notStrictEqual(a, pool('#65432180'));
  assert.ok(Object.isFrozen(a));
  assert.notStrictEqual(a, bindings.createBackgroundPool()('#12345680'));
});

import { buildUil } from './builder.js';
import { flatteningFixture } from './flattening.fixture.js';
import { Raycaster, Vector3 } from './vendor/three.module.min.js';

test('GH-29 AC-2: shared background descriptors preserve layout, clipping, visibility and hits', () => {
  const doc = flatteningFixture().document;
  doc.root.bind.width = 'width';
  const off = buildUil(doc);
  const on = buildUil(doc, {shareStaticBackgrounds: true});
  const observe = ui => {
    ui.root.updateWorldMatrix(true, true);
    const hit = ui.pick(new Raycaster(ui.root.localToWorld(new Vector3(13, 11, 5)), new Vector3(0, 0, -1)));
    return {hit, meshes: ui.root.children.map(m => ({id:m.userData.uilId, order:m.renderOrder, position:m.position.toArray(), scale:m.scale.toArray(), visible:m.visible, color:m.material.color.getHexString(), opacity:m.material.opacity, clips:m.material.clippingPlanes?.map(p => [p.normal.toArray(), p.constant])}))};
  };
  try {
    assert.deepEqual(observe(on), observe(off));
    off.updateState({open:false}); on.updateState({open:false});
    assert.deepEqual(observe(on), observe(off));
    off.updateState({open:true, width:0.5}); on.updateState({open:true, width:0.5});
    assert.deepEqual(observe(on), observe(off));
  } finally { off.dispose(); on.dispose(); }
});

test('GH-29 AC-3: separate materials and geometry release once in either mode', () => {
  for (const shareStaticBackgrounds of [false, true]) {
    const ui = buildUil(flatteningFixture().document, {shareStaticBackgrounds});
    const meshes = [...ui.root.children];
    assert.equal(new Set(meshes.map(m => m.material)).size, meshes.length);
    const resources = new Set(meshes.flatMap(m => [m.material, m.geometry]));
    const counts = new Map();
    for (const resource of resources) resource.addEventListener('dispose', () => counts.set(resource, (counts.get(resource) ?? 0) + 1));
    ui.dispose(); ui.dispose();
    assert.equal(ui.root.children.length, 0);
    for (const resource of resources) assert.equal(counts.get(resource), 1);
    const replacement = buildUil(flatteningFixture().document, {shareStaticBackgrounds});
    assert.ok(replacement.getObjectByUilId('example'));
    replacement.dispose();
  }
});

test('GH-29 AC-3: image fallback and rebinding use the same resolver path in both modes', () => {
  const doc = flatteningFixture().document;
  doc.root.children[0].style = {image:'fallback.png'};
  doc.root.children[0].bind = {image:'image'};
  const run = shareStaticBackgrounds => {
    const paths = [];
    const ui = buildUil(doc, {shareStaticBackgrounds, state:{image:'missing.png'}, resolveAsset(path) { paths.push(path); return null; }, onDiagnostic() {}});
    ui.updateState({image:'other.png'});
    ui.dispose();
    return paths;
  };
  assert.deepEqual(run(true), ['missing.png', 'fallback.png', 'other.png', 'fallback.png']);
  assert.deepEqual(run(true), run(false));
});

test('GH-29 AC-1: actual build shares immutable descriptors only when enabled', () => {
  const doc = flatteningFixture().document;
  doc.root.style.background = '#12345680';
  doc.root.children[0].style.background = '#12345680';
  doc.root.children[0].children[0].style = {background:'#65432180'};
  function descriptors(shareStaticBackgrounds) {
    const found = new Map();
    const ui = buildUil(doc, {shareStaticBackgrounds, onBackgroundDescriptor: (id, descriptor) => found.set(id, descriptor)});
    ui.dispose();
    return found;
  }
  const on = descriptors(true), off = descriptors(false);
  assert.equal(on.size, 5);
  assert.strictEqual(on.get('example'), on.get('example/outer'));
  assert.notStrictEqual(on.get('example'), on.get('example/outer/inner'));
  assert.notStrictEqual(off.get('example'), off.get('example/outer'));
  assert.ok(Object.isFrozen(on.get('example')));
});

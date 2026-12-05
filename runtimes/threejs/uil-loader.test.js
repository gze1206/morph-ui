import {test} from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {validateUil} from './uil-loader.js';
import * as runtime from './renderer.js';
import * as THREE from './vendor/three.module.min.js';
import {bindingKeys, resolveBinding, parseColor, absoluteLayout, clickEvent, sliceAxis, textLayout} from './bindings.js';
import {flatteningFixture} from './flattening.fixture.js';
const document = () => ({version:1,name:'test',viewport:{width:100,height:100},root:{id:'root',kind:'panel',layout:{x:0,y:0,width:100,height:100},children:[]}});
test('accepts valid documents and unknown fields', () => { const d=document(); d.extra=true; assert.equal(validateUil(d),d); });
test('rejects missing fields, duplicate ids and invalid kinds', () => { for (const child of [{id:'root',kind:'panel',layout:{x:0,y:0,width:1,height:1}},{id:'x',kind:'unknown',layout:{x:0,y:0,width:1,height:1}},{id:'x',kind:'button',layout:{x:0,y:0,width:1,height:1}}]) { const d=document(); d.root.children.push(child); assert.throws(()=>validateUil(d)); } });
test('applies parent-relative layout without clipping', () => { assert.deepEqual(absoluteLayout({x:-20,y:200,width:30,height:40},50,10),{x:30,y:210,width:30,height:40}); });
test('interprets RGB and RGBA colors and rejects malformed colors', () => { assert.deepEqual(parseColor('#11223380'),{rgb:'#112233',opacity:128/255}); assert.deepEqual(parseColor('#abcdef'),{rgb:'#abcdef',opacity:1}); const d=document(); d.root.style={color:'#123'}; assert.throws(()=>validateUil(d)); });
test('maps click events and rejects nonstring events', () => { const d=document(); d.root.children.push({id:'b',kind:'button',text:'OK',layout:{x:0,y:0,width:1,height:1},events:{click:'accept'}}); assert.deepEqual(clickEvent(validateUil(d).root.children[0]),{id:'b',event:'accept'}); assert.equal(clickEvent(d.root),null); d.root.children[0].events.click=4; assert.throws(()=>validateUil(d)); });
test('resolves text, width, visibility and missing state', () => { const n={kind:'label',text:'base',layout:{width:100},bind:{text:'골드 {gold} {missing}',width:'hp',visible:'open'}}; assert.deepEqual(resolveBinding(n,{gold:9,hp:0.4,open:false}),{text:'골드 9 ',width:40,visible:false,image:null}); assert.deepEqual(resolveBinding(n,{}),{text:'골드  ',width:100,visible:true,image:null}); assert.equal(resolveBinding(n,{hp:2}).width,100); assert.equal(resolveBinding(n,{hp:-2}).width,0); assert.deepEqual([...bindingKeys(n.bind)],['gold','missing','hp','open']); });
test('rejects invalid bindings', () => { const d=document(); d.root.bind={visible:3}; assert.throws(()=>validateUil(d)); });
test('validates and preserves image settings', () => { const d=document(); d.root.style={image:'ui/frame.png',imageSlice:[4,5,6,7],imageTint:'#abcdef'}; assert.equal(validateUil(d).root.style.image,'ui/frame.png'); d.root.style.imageSlice=[1,2]; assert.throws(()=>validateUil(d)); });
test('computes nine slice borders and clamps small destinations', () => { assert.deepEqual(sliceAxis(100,20,4,6),{positions:[0,4,94,100],uv:[0,0.2,0.7,1]}); assert.deepEqual(sliceAxis(5,20,4,6).positions,[0,2,2,5]); });

test('resolves image binding and dependencies', () => { const n={layout:{width:2},style:{image:'fallback.png'},bind:{image:'itemImage'}};assert.equal(resolveBinding(n,{itemImage:'new.png'}).image,'new.png');assert.equal(resolveBinding(n,{itemImage:''}).image,'fallback.png');assert.equal(resolveBinding(n,{}).image,'fallback.png');assert.deepEqual([...bindingKeys(n.bind)],['itemImage']);const d=document();d.root.bind={image:3};assert.throws(()=>validateUil(d)); });

test('text defaults and nine-slice content alignment', () => {
 const label=textLayout({kind:'label'},100,40);assert.deepEqual([label.x,label.y,label.align,label.valign],[0,0,'left','top']);
 const button=textLayout({kind:'button',style:{image:'button.png',imageSlice:[10,8,20,12]}},100,40);
 assert.deepEqual([button.left,button.top,button.width,button.height,button.x,button.y],[10,8,70,20,45,18]);
 const clamped=textLayout({kind:'button',style:{image:'x',imageSlice:[20,20,20,20]}},100,100,20,20);assert.deepEqual([clamped.left,clamped.top,clamped.width,clamped.height],[10,10,80,80]);
 const custom=textLayout({kind:'button',style:{textAlign:'right',verticalAlign:'bottom'}},100,40);assert.deepEqual([custom.x,custom.y],[100,40]);
 const d=document();d.root.style={textAlign:'middle'};assert.throws(()=>validateUil(d));d.root.style={verticalAlign:'center'};assert.throws(()=>validateUil(d));
});
test('validates clip flag', () => { const d = document(); d.root.style = {clip:true}; assert.equal(validateUil(d).root.style.clip,true); d.root.style.clip = 'yes'; assert.throws(() => validateUil(d)); });

const fixtureRoot = new URL('../../tests/fixtures/', import.meta.url);
const readFixture = path => JSON.parse(readFileSync(new URL(path, fixtureRoot), 'utf8'));
const caseDocument = entry => entry.path ? readFixture(entry.path) : entry.document;

test('GH-1 AC-2 shared fixtures describe the required cases for every consumer', () => {
  const cases = readFixture('uil-v1/cases.json');
  assert.deepEqual(new Set(cases.map(entry => entry.id)), new Set([
    'wire', 'inventory', 'hud', 'behavior', 'missing-text', 'duplicate-id', 'empty-id',
    'missing-children', 'negative-size', 'zero-viewport', 'non-finite-coordinate', 'fractional-slice',
    'integral-slice-decimal', 'integral-slice-exponent', 'slice-over-int32', 'invalid-slice', 'invalid-event', 'invalid-bind'
  ]));
  assert.equal(cases.length, new Set(cases.map(entry => entry.id)).size);
  for (const entry of cases) {
    const doc = caseDocument(entry);
    assert.equal(doc.version, 1, entry.id);
    assert.deepEqual(Object.keys(entry.diagnostics).sort(), ['godot', 'threejs', 'uxml'], entry.id);
    for (const diagnostic of Object.values(entry.diagnostics)) {
      assert.ok(diagnostic === null || (typeof diagnostic === 'string' && diagnostic.length > 0), entry.id);
    }
  }
});

test('GH-1 AC-3 Three.js validates the shared fixtures', async t => {
  for (const entry of readFixture('uil-v1/cases.json')) {
    await t.test(entry.id, () => {
      const doc = caseDocument(entry);
      const expected = entry.diagnostics.threejs;
      if (expected === null) assert.equal(validateUil(doc), doc);
      else assert.throws(() => validateUil(doc), {message: expected});
    });
  }
});

test('GH-1 AC-3 Three.js resolves the shared geometry, event and bindings', () => {
  const entry = readFixture('uil-v1/cases.json').find(entry => entry.id === 'behavior');
  const {root} = validateUil(caseDocument(entry));
  const {boundary, slice, click, clickDifferences, bindings} = entry.observations;
  const node = id => root.children.find(child => child.id === id);
  const geometry = ({x, y, width, height}) => [x, y, width, height];

  assert.equal(root.style.clip, true);
  assert.deepEqual(geometry(node(boundary.id).layout), boundary.local);
  assert.deepEqual(geometry(absoluteLayout(node(boundary.id).layout, root.layout.x, root.layout.y)), boundary.absolute);
  const frame = node(slice.id);
  assert.deepEqual(frame.style.imageSlice, slice.margins);
  const image = readFileSync(new URL(frame.style.image, new URL('../', import.meta.url)));
  const sourceWidth = image.readUInt32BE(16); // PNG IHDR width
  assert.equal(sourceWidth, slice.sourceWidth);
  const [left, , right] = frame.style.imageSlice;
  assert.deepEqual(sliceAxis(frame.layout.width, sourceWidth, left, right).positions, slice.horizontalPositions);
  assert.deepEqual(clickEvent(node(click.id)), click);
  for (const {id, threejs} of clickDifferences) {
    assert.deepEqual(clickEvent(node(id)), threejs === null ? null : {id, event: threejs});
  }

  const state = {};
  for (const step of bindings.steps) {
    Object.assign(state, step.state);
    const {width, visible, image} = resolveBinding(node(bindings.panelId), state);
    const {text} = resolveBinding(node(bindings.labelId), state);
    assert.deepEqual({text, width, visible, image}, {text: step.text, width: step.width, visible: step.visible, image: step.image});
  }
});

test('GH-3 AC-1 builds, picks and disposes UIL objects in a host scene', () => {
  const doc = document();
  Object.assign(doc.root, {style: {clip: true}, bind: {visible: 'open'}});
  doc.root.children.push({
    id: 'target', kind: 'panel', layout: {x: 90, y: 20, width: 20, height: 10},
    events: {click: 'open'}, bind: {width: 'ratio'},
  });
  assert.equal(typeof runtime.buildUil, 'function');
  const ui = runtime.buildUil(doc);
  assert.equal(ui.root.parent, null);
  const mesh = ui.getObjectByUilId('target');
  assert.deepEqual(mesh.position.toArray(), [100, 25, 0]);
  assert.equal(ui.getObjectByUilId('missing'), undefined);
  const host = new THREE.Scene();
  const parent = new THREE.Group();
  host.add(parent);
  parent.add(ui.root);
  parent.position.set(30, -12, 2);
  ui.root.rotation.z = Math.PI / 2;
  ui.root.scale.set(2, 3, 1);
  function pick(x) {
    const world = ui.root.localToWorld(new THREE.Vector3(x, 25, 10));
    return ui.pick(new THREE.Raycaster(world, new THREE.Vector3(0, 0, -1)));
  }
  assert.deepEqual(pick(95), {id: 'target', event: 'open'});
  assert.equal(pick(105), null);
  ui.updateState({ratio: 0.25});
  assert.equal(mesh.scale.x, 5);
  ui.updateState({ratio: 0.25, open: false}, ['open']);
  assert.equal(pick(92), null);

  let releases = 0;
  for (const resource of [mesh.geometry, mesh.material]) {
    resource.addEventListener('dispose', () => releases++);
  }
  ui.dispose();
  ui.dispose();
  assert.equal(ui.root.parent, null);
  assert.deepEqual(host.children, [parent]);
  assert.equal(ui.root.children.length, 0);
  assert.equal(ui.getObjectByUilId('target'), undefined);
  assert.equal(releases, 2);
});

test('GH-3 AC-1 treats omitted state keys as missing and accepts null bindings', () => {
  const doc = document();
  doc.root.children.push({
    id: 'optional', kind: 'panel', layout: {x: 0, y: 0, width: 20, height: 20},
    bind: null,
  });
  const ui = runtime.buildUil(doc);
  try {
    assert.ok(ui.getObjectByUilId('optional'));
    assert.deepEqual([...bindingKeys({width: ''})], ['']);
    const node = {layout: {width: 20}, bind: {text: '{constructor}', width: ''}};
    const state = Object.create({constructor: 'inherited'});
    assert.equal(resolveBinding(node, state).text, '');
    state.constructor = 'own';
    state[''] = 0.5;
    assert.equal(resolveBinding(node, state).text, 'own');
    assert.equal(resolveBinding(node, state).width, 10);
  } finally {
    ui.dispose();
  }
});

test('GH-10 AC-1 flattens static wrappers without changing logical objects or world geometry', () => {
  const {document, outer, inner, lower, upper} = flatteningFixture();
  const before = runtime.buildUil(document, {state: {open: false}});
  const after = runtime.buildUil(document, {state: {open: false}, flattenStaticWrappers: true});
  try {
    assert.equal(before.root.children.length, 5);
    assert.equal(after.root.children.length, 3, 'two wrappers have no initial render meshes');
    const expectedOrder = before.root.children.slice(-2).map(mesh => [mesh.userData.uilId, mesh.renderOrder]);
    assert.deepEqual(after.root.children.slice(-2).map(mesh => [mesh.userData.uilId, mesh.renderOrder]), expectedOrder);
    for (const ui of [before, after]) {
      const host = new THREE.Group();
      host.position.set(30, -12, 2);
      host.add(ui.root);
      ui.root.rotation.z = Math.PI / 2;
      ui.root.scale.set(2, 3, 1);
    }
    for (const id of [outer.id, inner.id, lower.id, upper.id]) {
      const reference = before.getObjectByUilId(id);
      const object = after.getObjectByUilId(id);
      assert.equal(object, after.getObjectByUilId(id), 'stable mesh identity');
      assert.equal(object.userData.uilId, id);
      assert.equal(object.parent, after.root);
      assert.deepEqual(object.getWorldPosition(new THREE.Vector3()).toArray(), reference.getWorldPosition(new THREE.Vector3()).toArray());
      assert.deepEqual(object.matrixWorld.toArray(), reference.matrixWorld.toArray());
      assert.equal(object.material.opacity, reference.material.opacity);
      assert.deepEqual(object.material.clippingPlanes, reference.material.clippingPlanes);
      assert.equal(object.visible, false);
    }
    after.updateState({open: true}, ['open']);
    assert.ok(after.root.children.every(mesh => mesh.visible));
    assert.equal(after.getObjectByUilId('missing'), undefined);
  } finally {
    before.dispose();
    after.dispose();
  }
  assert.equal(after.getObjectByUilId(outer.id), undefined);
  assert.equal(after.root.children.length, 0);
});

test('GH-10 AC-1 does not materialize a wrapper from a disposal callback', () => {
  const {document, outer} = flatteningFixture();
  const ui = runtime.buildUil(document, {flattenStaticWrappers: true});
  const rootMesh = ui.getObjectByUilId(document.root.id);
  let observed;
  rootMesh.material.addEventListener('dispose', () => {
    observed = ui.getObjectByUilId(outer.id);
  });
  ui.dispose();
  assert.equal(ui.root.children.length, 0);
  assert.equal(observed, undefined);
  assert.equal(ui.getObjectByUilId(outer.id), undefined);
});

test('GH-10 AC-1 allows existing mesh lookup during disposal', () => {
  const {document, outer} = flatteningFixture();
  for (const options of [{}, {flattenStaticWrappers: true}]) {
    const ui = runtime.buildUil(document, options);
    const rootMesh = ui.getObjectByUilId(document.root.id);
    const existing = ui.getObjectByUilId(outer.id);
    let observed;
    rootMesh.material.addEventListener('dispose', () => {
      observed = ui.getObjectByUilId(outer.id);
    });
    ui.dispose();
    assert.ok(observed === existing, 'disposal callback can read the existing mesh');
    assert.equal(ui.getObjectByUilId(outer.id), undefined);
    assert.equal(ui.root.children.length, 0);
  }
});

test('GH-10 AC-1 does not return or reregister a lazy wrapper disposed by its childadded listener', () => {
  const {document, outer} = flatteningFixture();
  const ui = runtime.buildUil(document, {flattenStaticWrappers: true});
  let added, observed;
  ui.root.addEventListener('childadded', event => {
    added = event.child;
    observed = ui.getObjectByUilId(outer.id);
    ui.dispose();
  });
  const result = ui.getObjectByUilId(outer.id);
  assert.equal(result, undefined);
  assert.equal(added.userData.uilId, outer.id);
  assert.equal(observed, added);
  assert.equal(ui.getObjectByUilId(outer.id), undefined);
  assert.equal(ui.root.children.length, 0);
});

test('GH-10 AC-2 preserves hit targets through overlap, clipping and state changes', () => {
  const {document, lower, upper} = flatteningFixture();
  const before = runtime.buildUil(document);
  const after = runtime.buildUil(document, {flattenStaticWrappers: true});
  const points = [[7, 11], [16, 15], [32, 15], [34, 15], [16, 32]];
  function hits(ui) {
    return points.map(([x, y]) => {
      const from = ui.root.localToWorld(new THREE.Vector3(x, y, 5));
      return ui.pick(new THREE.Raycaster(from, new THREE.Vector3(0, 0, -1)));
    });
  }
  const lowerClick = lower.events.click;
  const upperClick = upper.events.click;
  try {
    assert.equal(after.root.children.length, before.root.children.length - 2, 'exercise the flattened pick path');
    assert.deepEqual(hits(before), [
      {id: lower.id, event: lowerClick}, {id: upper.id, event: upperClick},
      {id: upper.id, event: upperClick}, null, null,
    ]);
    assert.deepEqual(hits(after), hits(before));
    for (const ui of [before, after]) {
      ui.updateState({open: false}, ['open']);
      assert.deepEqual(hits(ui), points.map(() => null));
      ui.updateState({open: true}, ['open']);
    }
    assert.deepEqual(hits(after), hits(before));
  } finally {
    before.dispose();
    after.dispose();
  }
});

test('GH-10 AC-3 keeps wrappers with visual, interactive or unrecognized semantics', () => {
  const {document, outer, inner} = flatteningFixture();
  const cases = [
    {style: {clip: true}},
    {style: {background: '#0000ff80'}},
    {style: {image: 'fallback.png'}},
    {style: {opacity: 0.5}},
    {bind: {visible: 'open'}},
    {bind: {width: 'width'}},
    {events: {click: 'wrapper.click'}},
    {focusable: true},
    {transform: {scale: 2}},
    {layout: {...outer.layout, rotation: 90}},
    {kind: 'grid', grid: {columns: 1, cellWidth: 2, cellHeight: 2, gapX: 0, gapY: 0}},
    {children: []},
  ];
  for (const boundary of cases) {
    const doc = structuredClone(document);
    Object.assign(doc.root.children[0], boundary);
    const ui = runtime.buildUil(doc, {
      flattenStaticWrappers: true,
      resolveAsset: () => null,
      onDiagnostic: () => {},
    });
    try {
      const ids = ui.root.children.map(mesh => mesh.userData.uilId);
      assert.ok(ids.includes(doc.root.id), 'root remains');
      assert.ok(ids.includes(outer.id), JSON.stringify(boundary));
      assert.ok(!ids.includes(inner.id), 'independent static descendant is eligible');
    } finally {
      ui.dispose();
    }
  }
});

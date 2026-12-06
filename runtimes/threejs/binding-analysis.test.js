import {test} from 'node:test';
import assert from 'node:assert/strict';
import {validatedBindingAnalysis} from './binding-analysis.js';
const doc = {root:{id:'root',bind:{text:'{a} {b}',width:'a'},children:[]}};
const valid = [['a','root','text'],['b','root','text'],['a','root','width']];
test('GH-28 AC-3 accepts complete analysis and rejects invalid data', () => {
  assert.deepEqual([...validatedBindingAnalysis(doc, valid).get('root')], ['a','b']);
  for (const bad of [null, valid.slice(1), [...valid,['x','root','text']], [...valid,['a','root','unknown']], [['a','other','text']]]) {
    assert.equal(validatedBindingAnalysis(doc,bad), null);
  }
});

test('GH-28 AC-3 rejects unrecognized binding properties', () => {
  const future = {root:{id:'root',bind:{future:'some-key'},children:[]}};
  assert.equal(validatedBindingAnalysis(future, []), null);
});

import {buildUil} from './builder.js';
import * as runtimeMount from './renderer.js';
import * as THREE from './vendor/three.module.min.js';

test('GH-28 AC-4 state, clipping, fallback and replacement match the baseline', () => {
  const makeDoc = (key = 'ratio') => ({version:1,name:'replay',viewport:{width:100,height:100},root:{
    id:'root',kind:'panel',layout:{x:0,y:0,width:100,height:100},style:{clip:true},bind:{width:key,visible:'open'},children:[
      {id:'child',kind:'panel',layout:{x:70,y:10,width:20,height:20},events:{click:'hit'},children:[]},
    ],
  }});
  const analysis = key => [[key,'root','width'],['open','root','visible']];
  const pick = ui => ui.pick(new THREE.Raycaster(new THREE.Vector3(75,20,10),new THREE.Vector3(0,0,-1)))?.id ?? null;
  function replay(option) {
    let ui = buildUil(makeDoc(), option(analysis('ratio')));
    const values = [];
    const observe = () => values.push([ui.getObjectByUilId('root').scale.x,ui.getObjectByUilId('child').visible,pick(ui)]);
    observe();
    ui.updateState({ratio:0.4,open:true},['ratio','open']); observe();
    ui.updateState({ratio:0.4,open:false},['open']); observe();
    ui.updateState({ratio:null,open:null},['ratio','open']); observe();
    ui.dispose();
    ui = buildUil(makeDoc('other'), option(analysis('other')));
    ui.updateState({other:0.4,open:true},['other','open']); observe();
    ui.dispose();
    return values;
  }
  const expected = [[100,true,'child'],[40,true,null],[40,false,null],[100,true,'child'],[40,true,null]];
  assert.deepEqual(replay(() => ({})), expected);
  assert.deepEqual(replay(bindingAnalysis => ({bindingAnalysis})), expected);
  assert.deepEqual(replay(bindingAnalysis => ({bindingAnalysis:bindingAnalysis.slice(1)})), expected);
});

test('GH-28 AC-5 retries an image after its path changes in both paths', () => {
  const original = THREE.TextureLoader.prototype.load;
  const attempts = [];
  THREE.TextureLoader.prototype.load = function(url,onLoad,onProgress,onError) {
    const texture = new THREE.Texture(); texture.image = {width:10,height:10};
    attempts.push({url, succeed: () => onLoad(texture), fail: () => onError(new Error('missing'))});
    return texture;
  };
  const doc = {version:1,name:'images',viewport:{width:100,height:100},root:{id:'root',kind:'panel',layout:{x:0,y:0,width:100,height:100},bind:{image:'art'},children:[]}};
  const analysis = [['art','root','image']];
  try {
    for (const option of [{},{bindingAnalysis:analysis},{bindingAnalysis:[]}]) {
      attempts.length = 0;
      const ui = buildUil(doc,{...option,state:{art:'first.png'},resolveAsset:p=>p,onDiagnostic:()=>{}});
      attempts[0].fail();
      ui.updateState({art:'second.png'},['art']); attempts[1].succeed();
      ui.updateState({art:'first.png'},['art']); attempts[2].succeed();
      assert.deepEqual(attempts.map(x=>x.url),['first.png','second.png','first.png']);
      assert.equal(ui.root.children.filter(x=>x.material?.map).length,1);
      ui.dispose();
    }
  } finally { THREE.TextureLoader.prototype.load = original; }
});

test('GH-28 AC-4 mount replacement retains state, clipping and disposal with stale analysis', () => {
  const sceneAdd = THREE.Scene.prototype.add;
  const previous = {document:globalThis.document,window:globalThis.window,ResizeObserver:globalThis.ResizeObserver,getComputedStyle:globalThis.getComputedStyle};
  const groups = [];
  THREE.Scene.prototype.add = function(object) { if (object.isGroup) groups.push(object); return sceneAdd.call(this,object); };
  const element = () => ({style:{},addEventListener(){},removeEventListener(){},remove(){}});
  globalThis.document = {createElement:element};
  globalThis.window = {devicePixelRatio:1};
  globalThis.ResizeObserver = class { observe() {} disconnect() {} };
  globalThis.getComputedStyle = () => ({position:'relative'});
  const renderer = {domElement:element(),setPixelRatio(){},setSize(){},setViewport(){},setScissor(){},setScissorTest(){},render(){},dispose(){}};
  const container = {style:{},clientWidth:100,clientHeight:100,appendChild(){}};
  const doc = key => ({version:1,name:'mount',viewport:{width:100,height:100},root:{id:'root',kind:'panel',layout:{x:0,y:0,width:100,height:100},style:{clip:true},bind:{width:key},children:[{id:'child',kind:'panel',layout:{x:70,y:10,width:20,height:20},events:{click:'hit'},children:[]}]}});
  const originalDoc = doc('old');
  const newDoc = doc('new');
  const snapshots = [];
  try {
    for (const bindingAnalysis of [undefined,[['old','root','width']]]) {
      const mount = runtimeMount.mountUilWithRenderer(container,{document:originalDoc,bindingAnalysis},() => renderer);
      mount.setState({old:0.5,new:0.25});
      const oldGroup = groups.at(-1), oldRoot = oldGroup.children.find(x=>x.userData.uilId==='root');
      let disposed = false; oldRoot.material.addEventListener('dispose',()=>{disposed=true;});
      mount.setDocument(newDoc);
      const current = groups.at(-1), root = current.children.find(x=>x.userData.uilId==='root');
      const child = current.children.find(x=>x.userData.uilId==='child');
      current.updateWorldMatrix(true,true); child.onBeforeRender();
      const clip = child.material.clippingPlanes;
      snapshots.push({state:mount.getState(),width:root.scale.x,oldDetached:oldGroup.parent===null,disposed,clipRight:clip[1].constant});
      mount.setState({new:0.75});
      snapshots.at(-1).updated = root.scale.x;
      mount.dispose();
    }
  } finally {
    THREE.Scene.prototype.add = sceneAdd;
    for (const [key,value] of Object.entries(previous)) { if (value === undefined) delete globalThis[key]; else globalThis[key] = value; }
  }
  const expected = {state:{old:0.5,new:0.25},width:25,oldDetached:true,disposed:true,clipRight:25,updated:75};
  assert.deepEqual(snapshots,[expected,expected]);
});



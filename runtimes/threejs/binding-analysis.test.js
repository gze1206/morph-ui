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

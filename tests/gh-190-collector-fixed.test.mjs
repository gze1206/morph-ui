import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {collectorMismatch} from '../tools/gh51-pilot.mjs';

// GH-190: compare the fixed collector check directly with the JS implementation.
test('GH-190 collector fixed fields match JS for mutations and depth',()=>{
  const fixed={source:{commit:'abc'},environment:{browser:{value:'Chromium'}}};
  const valid={sourceCommit:'abc',sourceClean:true,browser:'Chromium'};
  const inputs=[{fixed,data:valid},{data:Object.fromEntries(Object.entries(valid).reverse()),fixed},...['sourceCommit','sourceClean','browser'].flatMap(key=>[null,true,false,'abc',[],{},0].map(value=>({fixed,data:{...valid,[key]:value}}))),{fixed:{...fixed,source:{commit:null}},data:{...valid,sourceCommit:null}},{fixed:{...fixed,source:{}},data:{sourceClean:true,browser:'Chromium'}}];
  for(const input of inputs) {
    const expected=JSON.stringify(collectorMismatch(input.fixed,input.data))+'\n';
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-fixed'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,expected);
  }
  for(const [depth,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<depth;i++)extra=[extra];
    const input={fixed,data:valid,extra},actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-fixed'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted)assert.equal(actual.stdout,JSON.stringify(collectorMismatch(fixed,valid))+'\n');else assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {collectorMismatch} from '../tools/gh51-pilot.mjs';
import {readFileSync} from 'node:fs';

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
  const shortCircuit={fixed:{source:{commit:'other'}},data:valid};
  assert.equal(collectorMismatch(shortCircuit.fixed,shortCircuit.data),'collector source does not match the fixed clean commit');
  const outside=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-fixed'],{input:JSON.stringify(shortCircuit),encoding:'utf8',timeout:30000});
  assert.equal(outside.status,1);assert.equal(outside.stderr.trim(),'invalid-input');
  for(const [depth,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<depth;i++)extra=[extra];
    const input={fixed,data:valid,extra},actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-fixed'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted)assert.equal(actual.stdout,JSON.stringify(collectorMismatch(fixed,valid))+'\n');else assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

test('GH-190 fixed and collector fields compare JS strict equality',()=>{
  const values=[null,true,false,'different',[],{},undefined];
  for(const field of ['source','browser']) for(const side of ['fixed','data','both']) for(const value of values) {
    const fixed={source:{commit:'abc',extra:1},environment:{browser:{value:'Chromium',extra:2},extra:3},extra:4};
    const data={sourceCommit:'abc',sourceClean:true,browser:'Chromium',extra:5};
    const target=field==='source'?fixed.source:fixed.environment.browser,key=field==='source'?'commit':'value',dataKey=field==='source'?'sourceCommit':'browser';
    if(side!=='data') {if(value===undefined) delete target[key];else target[key]=value;}
    if(side!=='fixed') {if(value===undefined) delete data[dataKey];else data[dataKey]=value;}
    // The CLI parses JSON, so object-valued fields are distinct references.
    const input=JSON.parse(JSON.stringify({fixed,data}));
    const expected=JSON.stringify(collectorMismatch(input.fixed,input.data))+'\n';
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-fixed'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    const label=`${field}/${side}/${JSON.stringify(value)}`;
    assert.equal(actual.status,0,`${label}: ${actual.stderr}`);assert.equal(actual.stdout,expected,label);
  }
});

test('GH-190 collector fixed fields compare archived process outputs',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  for(const block of [0,1]) {
    const evidence=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${block}.jsonl.processes.json`));
    for(const record of evidence.processRecords) {
      const data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
      const expected=JSON.stringify(collectorMismatch(plan.fixed,data))+'\n';
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-fixed'],{input:JSON.stringify({fixed:plan.fixed,data}),encoding:'utf8',timeout:30000});
      assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,expected);
    }
  }
});

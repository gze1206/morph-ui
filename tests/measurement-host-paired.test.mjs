import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {gh51PairedSummary,gh51BlockOrder} from '../tools/phase2-benchmark.mjs';

// GH-164 AC-6: paired summaries retain report bytes and exclusion order.
test('GH-164 AC-6 compares paired summaries with JS', () => {
  const header={planId:'a'.repeat(64),runId:'run-한글'};
  const scope={engine:'threejs',workload:'hud',stage:'display',cache:'cold',metric:'frame-ms',unit:'ms'};
  const base={groups:['off','on'],baseline:'off',candidate:'on',direction:'lower-is-better',attempts:3,scope};
  const rows=Array.from({length:2},(_,block)=>gh51BlockOrder(base.groups,block).map((group,position)=>({...scope,group,block,position,order:gh51BlockOrder(base.groups,block),status:'ok',value:group==='off'?10+block:8+block}))).flat();
  const cases=[{config:base,samples:rows},{config:{...base,direction:'higher-is-better'},samples:rows},
    {config:base,samples:rows.map((x,i)=>i===0?{...x,status:'excluded',value:null,reason:'불가'}:x)},
    {config:base,samples:[]}];
  for(const {config,samples} of cases) {
    const expected=JSON.stringify(gh51PairedSummary(header,config,samples))+'\n';
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','paired-summary'],{input:JSON.stringify({header,config,samples}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);
    assert.equal(actual.stdout,expected);
  }
});

// GH-164 AC-6: null, boolean and string values must not be coerced into valid samples.
test('GH-164 AC-6 rejects coerced paired sample values', () => {
  const header={planId:'a'.repeat(64),runId:'run'};
  const scope={engine:'threejs',workload:'hud',stage:'display',cache:'cold',metric:'frame-ms',unit:'ms'};
  const config={groups:['off','on'],baseline:'off',candidate:'on',direction:'lower-is-better',attempts:1,scope};
  for(const value of [null,true,'1']) {
    const samples=[{...scope,group:'off',block:0,position:0,order:['off','on'],status:'ok',value}];
    assert.throws(()=>gh51PairedSummary(header,config,samples));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','paired-summary'],{input:JSON.stringify({header,config,samples}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

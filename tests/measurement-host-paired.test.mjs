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

// GH-164 AC-6: three-group schedules, numeric property names and p95 retain JS order.
test('GH-164 AC-6 compares three-group and large paired inputs', () => {
  const header={planId:'b'.repeat(64),runId:'run'};
  const scope={engine:'threejs',workload:'hud',stage:'display',cache:'warm',metric:'frame-ms',unit:'ms'};
  const config={groups:['10','2','off'],baseline:'10',candidate:'2',direction:'lower-is-better',attempts:25,scope};
  const samples=Array.from({length:25},(_,block)=>gh51BlockOrder(config.groups,block).map((group,position)=>({...scope,group,block,position,order:gh51BlockOrder(config.groups,block),status:'ok',value:block+(group==='10'?1:0)}))).flat();
  const expected=JSON.stringify(gh51PairedSummary(header,config,samples))+'\n';
  const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','paired-summary'],{input:JSON.stringify({header,config,samples}),encoding:'utf8',timeout:30000});
  assert.equal(actual.status,0,actual.stderr);
  assert.equal(actual.stdout,expected);
});

// GH-164 AC-6: a supported deeply nested scope survives report re-parsing.
test('GH-164 AC-6 preserves deeply nested scope values', () => {
  const header={planId:'a'.repeat(64),runId:'run'};
  let nested=null; for(let i=0;i<70;i++) nested=[nested];
  const scope={engine:'threejs',workload:'hud',stage:'display',cache:'cold',metric:'frame-ms',unit:'ms',extra:nested};
  const config={groups:['off','on'],baseline:'off',candidate:'on',direction:'lower-is-better',attempts:1,scope};
  const expected=JSON.stringify(gh51PairedSummary(header,config,[]))+'\n';
  const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','paired-summary'],{input:JSON.stringify({header,config,samples:[]}),encoding:'utf8',timeout:30000});
  assert.equal(actual.status,0,actual.stderr);
  assert.equal(actual.stdout,expected);
});

// GH-164 AC-6: duplicate pairs, schedules and numeric limits reject without coercion.
test('GH-164 AC-6 checks paired schedule and input boundaries', () => {
  const header={planId:'a'.repeat(64),runId:'run'};
  const scope={engine:'threejs',workload:'hud',stage:'display',cache:'cold',metric:'frame-ms',unit:'ms'};
  const config={groups:['off','on'],baseline:'off',candidate:'on',direction:'lower-is-better',attempts:1,scope};
  const sample={...scope,group:'off',block:0,position:0,order:['off','on'],status:'ok',value:1};
  const bad=[{config,samples:[sample,sample]}, {config,samples:[{...sample,order:['on','off']}]},
    {config,samples:[{...sample,position:1}]}, {config,samples:[{...sample,block:1}]},
    ...[0,100001,1.5].map(attempts=>({config:{...config,attempts},samples:[]})),
    {config,samples:[{...sample,value:1.7e308},{...sample,group:'on',position:1,value:-1.7e308}]}];
  for(const item of bad) {
    assert.throws(()=>gh51PairedSummary(header,item.config,item.samples));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','paired-summary'],{input:JSON.stringify({header,...item}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
  const excluded=[{...sample,status:'excluded',value:12,reason:'pilot'}];
  const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','paired-summary'],{input:JSON.stringify({header,config,samples:excluded}),encoding:'utf8',timeout:30000});
  assert.equal(actual.status,0,actual.stderr);
  assert.equal(actual.stdout,JSON.stringify(gh51PairedSummary(header,config,excluded))+'\n');
  let extra=null; for(let i=0;i<257;i++) extra=[extra];
  const deep=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','paired-summary'],{input:JSON.stringify({header,config:{...config,scope:{...scope,extra}},samples:[]}),encoding:'utf8',timeout:30000});
  assert.equal(deep.status,1);
  assert.equal(deep.stderr.trim(),'depth-limit');
});

// GH-164 AC-6: JS accepts an array planId by coercion; this host rejects it explicitly.
test('GH-164 AC-6 documents array planId rejection', () => {
  const header={planId:['a'.repeat(64)],runId:'run'};
  const scope={engine:'threejs',workload:'hud',stage:'display',cache:'cold',metric:'frame-ms',unit:'ms'};
  const config={groups:['off','on'],baseline:'off',candidate:'on',direction:'lower-is-better',attempts:1,scope};
  assert.deepEqual(gh51PairedSummary(header,config,[]).planId,header.planId);
  const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','paired-summary'],{input:JSON.stringify({header,config,samples:[]}),encoding:'utf8',timeout:30000});
  assert.equal(actual.status,1);
  assert.equal(actual.stderr.trim(),'invalid-input');
});

// GH-164 AC-6: scope leaves at input depth 256 pass and depth 257 fails.
test('GH-164 AC-6 enforces the exact paired input depth boundary', () => {
  const header={planId:'a'.repeat(64),runId:'run'};
  const scope={engine:'threejs',workload:'hud',stage:'display',cache:'cold',metric:'frame-ms',unit:'ms'};
  for(const [count,accepted] of [[253,true],[254,false]]) {
    let extra=null; for(let i=0;i<count;i++) extra=[extra];
    const config={groups:['off','on'],baseline:'off',candidate:'on',direction:'lower-is-better',attempts:1,scope:{...scope,extra}};
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','paired-summary'],{input:JSON.stringify({header,config,samples:[]}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted) assert.equal(actual.stdout,JSON.stringify(gh51PairedSummary(header,config,[]))+'\n');
    else assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

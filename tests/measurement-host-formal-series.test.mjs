import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {gh51BlockProgress,gh51BlockOrder,gh51PairedSummary} from '../tools/phase2-benchmark.mjs';

// GH-164 AC-6: the formal report assembles registered criteria and paired series in JS order.
test('GH-164 AC-6 compares formal series report fields with JS', () => {
  const header={planId:'a'.repeat(64),runId:'formal-1'};
  const target={engine:'threejs',workload:'hud',stage:'display'};
  const plan={target,groups:['off','on'],comparisons:[{baseline:'off',candidate:'on',primary:{metric:'frame-ms',unit:'ms',direction:'lower-is-better'},guardrails:[{metric:'prepare-ms',unit:'ms',direction:'lower-is-better'}]}]};
  const series={cache:'cold',validTarget:2,maxAttempts:4};
  for(const validity of [[],[true,false,true],[false,false,false,false]]) {
    const samples=validity.flatMap((valid,block)=>gh51BlockOrder(plan.groups,block).flatMap((group,position)=>['frame-ms','prepare-ms'].map(metric=>({ ...target,cache:'cold',metric,unit:'ms',group,block,position,order:gh51BlockOrder(plan.groups,block),status:valid?'ok':'failed',value:valid?10+position:null,...(valid?{}:{reason:'failed'})}))));
    const status=validity.length?gh51BlockProgress(series,validity):'not-started';
    const summary=(metric,direction,comparison)=>gh51PairedSummary(header,{groups:plan.groups,baseline:comparison.baseline,candidate:comparison.candidate,direction,attempts:validity.length,scope:{...target,cache:series.cache,metric:metric.metric,unit:metric.unit}},samples.filter(sample=>sample.metric===metric.metric));
    const comparisons=validity.length?plan.comparisons.map(comparison=>({series:series.cache,baseline:comparison.baseline,candidate:comparison.candidate,criteria:comparison,primary:summary(comparison.primary,comparison.primary.direction,comparison),guards:Object.fromEntries(comparison.guardrails.map(guard=>[guard.metric,summary(guard,guard.direction==='lower-is-better'?'higher-is-better':'lower-is-better',comparison)]))})):[];
    const expected={series:{cache:series.cache,status,attempts:validity.length,valid:validity.filter(Boolean).length},comparisons};
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-series'],{input:JSON.stringify({header,plan,series,validity,samples}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);
    assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
  }
});

// GH-164 AC-6: the assembly never coerces non-boolean validity or non-numeric sample values.
test('GH-164 AC-6 rejects coerced formal series inputs', () => {
  const header={planId:'a'.repeat(64),runId:'formal-1'};
  const target={engine:'threejs',workload:'hud',stage:'display'};
  const plan={target,groups:['off','on'],comparisons:[{baseline:'off',candidate:'on',primary:{metric:'frame-ms',unit:'ms',direction:'lower-is-better'},guardrails:[]}]};
  const series={cache:'cold',validTarget:1,maxAttempts:1};
  for(const value of [null,true,'1']) {
    const scope={...target,cache:'cold',metric:'frame-ms',unit:'ms'};
    const samples=[{...scope,group:'off',block:0,position:0,order:['off','on'],status:'ok',value}];
    assert.throws(()=>gh51PairedSummary(header,{groups:plan.groups,baseline:'off',candidate:'on',direction:'lower-is-better',attempts:1,scope},samples));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-series'],{input:JSON.stringify({header,plan,series,validity:[true],samples}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
  for(const validity of [null,[1],['true']]) {
    assert.throws(()=>gh51BlockProgress(series,validity));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-series'],{input:JSON.stringify({header,plan,series,validity,samples:[]}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

// GH-164 AC-6: supported JSON leaves at depth 256 pass, while depth 257 fails.
test('GH-164 AC-6 enforces the exact formal series input depth', () => {
  const header={planId:'a'.repeat(64),runId:'formal-1'};
  const series={cache:'cold',validTarget:1,maxAttempts:1};
  for(const [count,accepted] of [[254,true],[255,false]]) {
    let extra=null; for(let i=0;i<count;i++) extra=[extra];
    const plan={extra};
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-series'],{input:JSON.stringify({header,plan,series,validity:[],samples:[]}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted) assert.equal(actual.stdout,JSON.stringify({series:{cache:'cold',status:'not-started',attempts:0,valid:0},comparisons:[]})+'\n');
    else assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

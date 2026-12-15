import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {summarizeGh51WarmPilot,gh51WarmPilotRules} from '../tools/gh51-warm-pilot.mjs';

// GH-164 AC-6: warm pilot block classification retains JS JSON bytes and issue order.
test('GH-164 AC-6 compares warm pilot block status with JS', () => {
  const plan={groups:['off','on'],warmup:2,rules:{...gh51WarmPilotRules,warmupPolicy:2},summary:{attempts:4,comparisons:[]}};
  const metrics={'frame-ms':1,'prepare-ms':2,'first-draw-ms':3};
  const output={warmup:2,warmupTrace:[metrics,metrics],metrics};
  const cases=[
    [{block:0,problems:[],outputs:{off:output,on:output}}],
    [{block:1,problems:['process failed'],outputs:{off:{...output,warmup:1},on:null}}],
    [{block:2,problems:[],outputs:{off:{...output,warmupTrace:[]},on:{...output,metrics:{...metrics,'prepare-ms':-1}}}}],
  ];
  for(const blocks of cases) {
    const expected=JSON.stringify(summarizeGh51WarmPilot({plan,blocks}).blockStatus)+'\n';
    const input=JSON.stringify({plan,blocks}).replaceAll('\"warmup\":2','\"warmup\":2.0');
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-block-status'],{input,encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);
    assert.equal(actual.stdout,expected);
  }
});


// GH-164 AC-6: invalid block lists fail in both implementations.
test('GH-164 AC-6 rejects invalid warm pilot block lists', () => {
  const plan={groups:['off','on'],warmup:2,rules:{...gh51WarmPilotRules,warmupPolicy:2},summary:{attempts:2,comparisons:[]}};
  for(const blocks of [[],[{block:2,problems:[]}],[{block:0,problems:[]},{block:0,problems:[]}],[{block:0}]]) {
    assert.throws(()=>summarizeGh51WarmPilot({plan,blocks}));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-block-status'],{input:JSON.stringify({plan,blocks}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
  }
});

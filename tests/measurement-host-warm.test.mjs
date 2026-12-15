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
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

// GH-164 AC-6: non-string names are rejected, never silently truncated.
test('GH-164 AC-6 rejects non-string group and metric names', () => {
  const base={groups:['off'],warmup:1,rules:{...gh51WarmPilotRules,warmupPolicy:1},summary:{attempts:1,comparisons:[]}};
  const plans=[{...base,groups:[123]}, {...base,rules:{...base.rules,primary:12}}, {...base,rules:{...base.rules,guards:[{metric:{a:1}}]}}];
  for (const plan of plans) {
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-block-status'],{input:JSON.stringify({plan,blocks:[{block:0,problems:[]}]}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

// GH-164 AC-6: raw JSON fixtures preserve Unicode, numeric edges and reason values.
test('GH-164 AC-6 compares warm status for raw JSON edge cases', () => {
  const plan={groups:['한글\n😀'],warmup:1,rules:{...gh51WarmPilotRules,primary:'값',guards:[],warmupPolicy:1},summary:{attempts:1,comparisons:[]}};
  const output={warmup:1,warmupTrace:[{'값':0}],metrics:{'값':0}};
  const base=JSON.stringify({plan,blocks:[{block:0,problems:[null,42,{x:'문자'}],outputs:{'한글\n😀':output}}]});
  const countCases=['null','"문자\\n"','[1,null,2]','{"key":1}'].map(value=>base.replace('"warmup":1,"warmupTrace"',`"warmup":${value},"warmupTrace"`));
  const duplicate=base.replace('"값":0','"값":-1,"값":0');
  for(const raw of [base,base.replaceAll('"값":0','"값":-0'),base.replace('"값":0','"값":1e-7'),base.replace('"값":0','"값":1e400'),base.replace('"metrics":{"값":0}','"metrics":{}'), ...countCases, duplicate]) {
    const expected=JSON.stringify(summarizeGh51WarmPilot(JSON.parse(raw)).blockStatus)+'\n';
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-block-status'],{input:raw,encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);
    assert.equal(actual.stdout,expected);
  }
});

// GH-164 AC-6: invalid counts and block containers report an input error.
test('GH-164 AC-6 rejects invalid warm plan counts and containers', () => {
  const base={groups:['off'],warmup:2,rules:{...gh51WarmPilotRules,warmupPolicy:2},summary:{attempts:2,comparisons:[]}};
  const block=[{block:0,problems:[]}];
  const inputs=[...[0,1.5,'2',2147483648].map(warmup=>({plan:{...base,warmup},blocks:block})),
    ...[0,1.5,'2'].map(attempts=>({plan:{...base,summary:{...base.summary,attempts}},blocks:block})),
    ...[0,1.5,'2',3].map(warmupPolicy=>({plan:{...base,rules:{...base.rules,warmupPolicy}},blocks:block})),{plan:base,blocks:{}}];
  for (const input of inputs) {
    const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-block-status'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(result.status,1);
    assert.equal(result.stderr.trim(),'invalid-input');
  }
});

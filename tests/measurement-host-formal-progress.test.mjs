import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {gh51BlockProgress} from '../tools/phase2-benchmark.mjs';

// GH-164 AC-6: formal series progress preserves the existing status and stop contract.
test('GH-164 AC-6 compares formal series progress with JS', () => {
  const cases=[{plan:{validTarget:2,maxAttempts:4},validity:[]},
    {plan:{validTarget:2,maxAttempts:4},validity:[true,false]},
    {plan:{validTarget:2,maxAttempts:4},validity:[true,false,true]},
    {plan:{validTarget:2,maxAttempts:4},validity:[false,false,false,false]},
    {plan:{validTarget:2,maxAttempts:4},validity:[true,true,false]},
    ...[null,true,'2',1.5,0].map(validTarget=>({plan:{validTarget,maxAttempts:4},validity:[]})),
    {plan:{validTarget:2,maxAttempts:4},validity:[null]},
    {plan:{validTarget:2,maxAttempts:4},validity:[false,false,false,false,false]},
    {plan:{validTarget:3,maxAttempts:2},validity:[]},
    ...[null,'4',1.5].map(maxAttempts=>({plan:{validTarget:2,maxAttempts},validity:[]})),
    ...[null,{},'true'].map(validity=>({plan:{validTarget:2,maxAttempts:4},validity})),
    {plan:null,validity:[]}, {validity:[]},
    {plan:{validTarget:1,maxAttempts:2},validity:[false,true]},
    {plan:{validTarget:Number.MAX_SAFE_INTEGER,maxAttempts:Number.MAX_SAFE_INTEGER},validity:[]},
    {plan:{validTarget:2**53,maxAttempts:2**53},validity:[]}];
  for(const input of cases) {
    let expected; try { expected=JSON.stringify(gh51BlockProgress(input.plan,input.validity))+'\n'; } catch { expected=null; }
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-progress'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,expected===null?1:0,actual.stderr);
    if(expected===null) assert.equal(actual.stderr.trim(),'invalid-input'); else assert.equal(actual.stdout,expected);
  }
});

// GH-164 AC-6: depth 256 is accepted and depth 257 is rejected.
test('GH-164 AC-6 enforces exact formal progress depth', () => {
  for(const [count,accepted] of [[254,true],[255,false]]) {
    let extra=null; for(let i=0;i<count;i++) extra=[extra];
    const input={plan:{validTarget:1,maxAttempts:1,extra},validity:[]};
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-progress'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted) assert.equal(actual.stdout,JSON.stringify(gh51BlockProgress(input.plan,input.validity))+'\n');
    else assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

// GH-164 AC-6: raw non-finite numbers and non-object roots are rejected.
test('GH-164 AC-6 rejects non-finite counts and non-object roots', () => {
  for(const raw of ['{"plan":{"validTarget":1e400,"maxAttempts":1e400},"validity":[]}','null','[]','1','"s"']) {
    const parsed=JSON.parse(raw);
    assert.throws(()=>gh51BlockProgress(parsed?.plan,parsed?.validity));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-progress'],{input:raw,encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

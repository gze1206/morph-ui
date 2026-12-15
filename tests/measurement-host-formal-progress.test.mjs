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
    {plan:{validTarget:2,maxAttempts:4},validity:[false,false,false,false,false]}];
  for(const input of cases) {
    let expected; try { expected=JSON.stringify(gh51BlockProgress(input.plan,input.validity))+'\n'; } catch { expected=null; }
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-progress'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,expected===null?1:0,actual.stderr);
    if(expected===null) assert.equal(actual.stderr.trim(),'invalid-input'); else assert.equal(actual.stdout,expected);
  }
});

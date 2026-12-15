import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {summarizeGh51WarmPilot,gh51WarmPilotRules} from '../tools/gh51-warm-pilot.mjs';

// GH-164 AC-6: warm-up settling retains JS iteration, tail and candidate bytes.
test('GH-164 AC-6 compares warm-up settling with JS', () => {
  for(const {values,policy} of [
    {values:[9,5,5,5,5]}, {values:[9,5,5,8,10]},
    {values:[9,5,5,8,10],policy:2}, {values:[3,3,3,3,3],policy:1},
  ]) {
    const rules={...gh51WarmPilotRules,guards:[],tailIterations:2};
    if(policy!==undefined) rules.warmupPolicy=policy; else delete rules.warmupPolicy;
    const plan={groups:['off','on'],warmup:4,rules,summary:{attempts:3,comparisons:[]}};
    const blocks=Array.from({length:3},(_,block)=>{
      const output=()=>({warmup:4,warmupTrace:values.slice(0,4).map(v=>({'frame-ms':v+block/10})),metrics:{'frame-ms':values[4]+block/10}});
      return {block,problems:[],outputs:{off:output(),on:output()}};
    });
    const summary=summarizeGh51WarmPilot({plan,blocks});
    const expected={iterations:summary.iterations,settle:summary.settle,warmup:summary.candidates.warmup};
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-settle'],{input:JSON.stringify({plan,blocks}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);
    assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
  }
});

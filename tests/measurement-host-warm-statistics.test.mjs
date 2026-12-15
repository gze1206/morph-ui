import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {summarizeGh51WarmPilot,gh51WarmPilotRules} from '../tools/gh51-warm-pilot.mjs';

// GH-164 AC-6: warm comparison statistics preserve the original report bytes.
test('GH-164 AC-6 compares warm primary and guard statistics with JS', () => {
  const defaultRules={...gh51WarmPilotRules,warmupPolicy:1,guards:[{metric:'prepare-ms',statistic:'p50'},{metric:'first-draw-ms',statistic:'p95'}]};
  for(const {rows,extra} of [
    {rows:[[10,8,3,4,5,7]]},
    {rows:[[10,8,3,4,5,7],[12,10,4,3,8,7],[14,13,6,5,9,12]]},
    {rows:[[0,0,0,0,0,0],[1e-7,0,1,1,2,2],[1,2,2,3,4,5]]},
    {rows:Array.from({length:25},(_,i)=>[2.675,0.3,0.2,0.1,10,10+(i===24?1:0)]), extra:{floorMs:0,gainShare:0.0333,guardShare:0.07,validTarget:7}},
    {rows:[[1.7e308,0,1.7e308,0,1.7e308,0],[0,1.7e308,0,1.7e308,0,1.7e308],[0,0,0,0,0,0]]},
  ]) {
    const rules={...defaultRules,...extra};
    const plan={groups:['off','on'],warmup:1,rules,summary:{attempts:rows.length,comparisons:[{baseline:'off',candidate:'on'}]}};
    const blocks=rows.map(([b,c,pb,pc,fb,fc],block)=>{
      const output=(value,prepare,first)=>{const metrics={'frame-ms':value,'prepare-ms':prepare,'first-draw-ms':first};return {warmup:1,warmupTrace:[metrics],metrics}};
      return {block,problems:[],outputs:{off:output(b,pb,fb),on:output(c,pc,fc)}};
    });
    const expected=summarizeGh51WarmPilot({plan,blocks}).series.cold.comparisons[0];
    if (rows.length === 25) { assert.equal(expected.guards[1].recommendedStatistic,'p95'); assert.equal(expected.guards[1].regression.p95,0); }
    if (rows[0][0]===1.7e308) assert.equal(JSON.parse(JSON.stringify(expected)).primary.robustSd,null);
    const input={baseline:'off',candidate:'on',rules,primary:{baseline:rows.map(x=>x[0]),candidate:rows.map(x=>x[1])},guards:[
      {baseline:rows.map(x=>x[2]),candidate:rows.map(x=>x[3])},{baseline:rows.map(x=>x[4]),candidate:rows.map(x=>x[5])}]};
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-comparison'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);
    assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
  }
});

// GH-164 AC-6: an incomplete pair is never treated as a report.
test('GH-164 AC-6 rejects incomplete warm comparison pairs', () => {
  const rules={...gh51WarmPilotRules,guards:[]};
  for (const primary of [{baseline:[],candidate:[]},{baseline:[1],candidate:[]},{baseline:[-1],candidate:[1]}]) {
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-comparison'],{input:JSON.stringify({baseline:'off',candidate:'on',rules,primary,guards:[]}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

// GH-164 AC-6: malformed rules, names and guard pairs fail with a specific error.
test('GH-164 AC-6 rejects malformed warm rules and guards', () => {
  const rule={...gh51WarmPilotRules,guards:[{metric:'m',statistic:'p95'}]};
  const pair={baseline:[1],candidate:[2]};
  const base={baseline:'off',candidate:'on',rules:rule,primary:pair,guards:[pair]};
  const cases=[
    {...base,primary:{baseline:['1'],candidate:[2]}},
    {...base,primary:{baseline:{},candidate:[2]}},
    {...base,rules:{...rule,validTarget:0}}, {...base,rules:{...rule,floorMs:-1}},
    {...base,rules:{...rule,gainShare:-1}}, {...base,rules:{...rule,guardShare:-1}},
    {...base,guards:[]}, {...base,guards:[{baseline:[1,2],candidate:[1,2]}]},
    {...base,rules:{...rule,guards:[{metric:'m',statistic:'p99'}]}},
    {...base,baseline:123}, {...base,candidate:null}, {...base,rules:{...rule,primary:123}},
  ];
  for(const item of cases) {
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-comparison'],{input:JSON.stringify(item),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
  for(const raw of [JSON.stringify(base).replace('"baseline":[1]','"baseline":[1e309]'), JSON.stringify(base).replace(',"guards":[{"baseline":[1],"candidate":[2]}]','')]) {
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-comparison'],{input:raw,encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

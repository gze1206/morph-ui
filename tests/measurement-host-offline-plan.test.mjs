import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {verifyGh51Registration} from '../tools/phase2-benchmark.mjs';

// GH-164 AC-2: offline plan checks preserve the existing registration result bytes.
test('GH-164 AC-2 compares offline plan registration with JS', () => {
  const bytes=Buffer.from(JSON.stringify({name:'한글',values:[0,-0,1e-7],flag:true}));
  const planId=createHash('sha256').update(bytes).digest('hex'), commit='a'.repeat(40);
  const freeze={planId,commit,planUrl:`https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/plan.json`,recordUrl:'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456',timestamp:'2026-01-01T00:00:00Z'};
  const start={planId,timestamp:'2026-01-01T00:00:01.000Z'};
  const cases=[{freeze,start},{freeze:{...freeze,planId:'0'.repeat(64)},start},
    {freeze:{...freeze,commit:'A'.repeat(40)},start}, {freeze:{...freeze,planUrl:freeze.planUrl+'?x=1'},start},
    {freeze:{...freeze,recordUrl:freeze.recordUrl.replace('123','0')},start},
    {freeze:{...freeze,timestamp:start.timestamp},start}, {freeze:start,start:freeze},
    ...[null,true,123].map(planId=>({freeze:{...freeze,planId},start}))];
  for(const item of cases) {
    let expected;try { expected=JSON.stringify(verifyGh51Registration(bytes,item.freeze,item.start))+'\n'; } catch { expected=null; }
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','offline-plan'],{input:JSON.stringify({planBase64:bytes.toString('base64'),...item}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,expected===null?1:0,actual.stderr);
    if(expected===null) assert.equal(actual.stderr.trim(),'invalid-input'); else assert.equal(actual.stdout,expected);
  }
});

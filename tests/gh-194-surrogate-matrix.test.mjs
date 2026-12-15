import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {isDeepStrictEqual} from 'node:util';
import {gh51WarmPilotRules,gh51WarmPilotPlanRules,summarizeGh51WarmPilot} from '../tools/gh51-warm-pilot.mjs';
import {verifyGh51Registration} from '../tools/phase2-benchmark.mjs';

const dll=process.env.MEASUREMENT_HOST_TEST_DLL??'tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';
const run=(op,input)=>spawnSync('dotnet',[dll,op],{input,encoding:'utf8',timeout:30000});

test('GH-194 warm surrogate group and metric presence agrees with JS',()=>{
  for(const key of ['\ud800','\udc00']) for(const missing of ['none','group','trace','metric']) {
    const plan={groups:[key],warmup:1,rules:{...gh51WarmPilotRules,primary:key,guards:[],warmupPolicy:1},summary:{attempts:1,comparisons:[]}};
    const output={warmup:1,warmupTrace:[{[key]:1}],metrics:{[key]:1}};
    if(missing==='trace')delete output.warmupTrace[0][key];
    if(missing==='metric')delete output.metrics[key];
    const input={plan,blocks:[{block:0,problems:[],outputs:missing==='group'?{}:{[key]:output}}]};
    const expected=JSON.stringify(summarizeGh51WarmPilot(input).blockStatus)+'\n';
    const actual=run('warm-block-status',JSON.stringify(input));
    assert.equal(actual.status,0,`${JSON.stringify(key)}/${missing}: ${actual.stderr}`);
    assert.equal(actual.stdout,expected);
  }
});

test('GH-194 fixture surrogate path presence, order and duplicates agree with JS',()=>{
  for(const key of ['\ud800','\udc00']) for(const missing of [false,true]) for(const paths of [[key],[key,key],['x',key],[key,'x']]) {
    const files={x:'b'.repeat(64)};if(!missing)files[key]='a'.repeat(64);
    const input=JSON.stringify({paths,files});
    const js=spawnSync('node',['tools/measurement-host-reference.mjs','fixture-hash'],{input,encoding:'utf8',timeout:30000});
    const actual=run('fixture-hash',input);
    assert.equal(actual.status,js.status,`${JSON.stringify(key)}/${missing}: ${actual.stderr}`);
    assert.equal(actual.stdout,js.stdout);if(js.status!==0)assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

test('GH-194 warm rules reject surrogate extra keys exactly as JS',()=>{
  const rules=gh51WarmPilotPlanRules();
  for(const key of ['\ud800','\udc00']) for(const extra of [false,true]) {
    const value=structuredClone(rules);if(extra)value[key]=1;
    const expected=isDeepStrictEqual(value,rules),actual=run('warm-rules',JSON.stringify(value));
    assert.equal(actual.status,expected?0:1,actual.stderr);
    if(!expected)assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

test('GH-194 plan and registration surrogate keys agree with JS',()=>{
  const commit='a'.repeat(40);
  for(const key of ['\ud800','\udc00']) for(const side of ['plan','freeze','start','all']) {
    const plan=side==='plan'||side==='all'?{[key]:1,name:'plan'}:{name:'plan'};
    const bytes=Buffer.from(JSON.stringify(plan)),planId=createHash('sha256').update(bytes).digest('hex');
    const freeze={planId,commit,planUrl:`https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/plan.json`,recordUrl:'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456',timestamp:'2026-01-01T00:00:00Z'};
    const start={planId,timestamp:'2026-01-01T00:00:01Z'};
    if(side==='freeze'||side==='all')freeze[key]=1;if(side==='start'||side==='all')start[key]=1;
    const expected=JSON.stringify(verifyGh51Registration(bytes,freeze,start))+'\n';
    const actual=run('offline-plan',JSON.stringify({planBase64:bytes.toString('base64'),freeze,start}));
    assert.equal(actual.status,0,`${JSON.stringify(key)}/${side}: ${actual.stderr}`);assert.equal(actual.stdout,expected);
  }
});

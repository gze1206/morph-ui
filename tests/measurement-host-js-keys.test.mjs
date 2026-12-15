import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';
import {gh51WarmPilotRules,summarizeGh51WarmPilot,gh51WarmPilotPlanRules} from '../tools/gh51-warm-pilot.mjs';
import {isDeepStrictEqual} from 'node:util';
const dll='tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';
const run=(operation,input)=>spawnSync('dotnet',[dll,operation],{input,encoding:'utf8',timeout:30000});

// GH-194: UTF-16 keys are compared by JS identity and the last duplicate wins.
test('GH-194 dynamic JSON keys match JS across collector, fixture and warm paths',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  const evidence=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const record=evidence.processRecords[0],base=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
  for(const key of ['\ud800','\udc00','é']) for(const side of ['first','last']) {
    const escaped=JSON.stringify(key),obj=JSON.stringify(base),raw=side==='first'?`{${escaped}:1,${obj.slice(1)}`:`${obj.slice(0,-1)},${escaped}:1}`;
    const records=structuredClone(evidence.processRecords);records[0].stdoutBase64=Buffer.from(raw).toString('base64');
    const result=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
    assert.ok(!result.invalidReasons.includes(`${record.group}: invalid collector output`));
    const actual=run('formal-collector-decode',JSON.stringify({record:records[0],target:plan.target}));
    assert.equal(actual.status,0,`${JSON.stringify(key)}/${side}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(JSON.parse(raw))+'\n');
  }
  for(const keys of ['"\\ud800":1,"\\ud800":2','"\\udc00":2,"\\udc00":1','"é":1,"\\u00e9":2','"\\u00e9":2,"é":1']) {
    const raw=JSON.stringify(base).replace('"metrics":{',`"metrics":{${keys},`);
    const records=structuredClone(evidence.processRecords);records[0].stdoutBase64=Buffer.from(raw).toString('base64');
    const reference=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
    assert.ok(!reference.invalidReasons.includes(`${record.group}: invalid collector output`));
    const actual=run('formal-collector-decode',JSON.stringify({record:records[0],target:plan.target}));
    assert.equal(actual.status,0,`${keys}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(JSON.parse(raw))+'\n');
  }
  for(const key of ['\ud800','\udc00','é']) for(const paths of [[key],[key,key],['x',key]]) {
    const hash='a'.repeat(64),input=JSON.stringify({paths,files:{[key]:hash,x:'b'.repeat(64)}});
    const js=spawnSync('node',['tools/measurement-host-reference.mjs','fixture-hash'],{input,encoding:'utf8',timeout:30000});
    const actual=run('fixture-hash',input);assert.equal(actual.status,js.status,actual.stderr);assert.equal(actual.stdout,js.stdout);
  }
  const fixture=`{"paths":["é","\\ud800"],"files":{"é":"${'a'.repeat(64)}","\\u00e9":"${'b'.repeat(64)}","\\ud800":"${'c'.repeat(64)}"}}`;
  const fixtureJs=spawnSync('node',['tools/measurement-host-reference.mjs','fixture-hash'],{input:fixture,encoding:'utf8',timeout:30000});
  const fixtureFs=run('fixture-hash',fixture);assert.equal(fixtureFs.status,fixtureJs.status,fixtureFs.stderr);assert.equal(fixtureFs.stdout,fixtureJs.stdout);
  for(const key of ['\ud800','\udc00','é']) {
    const p={groups:[key],warmup:1,rules:{...gh51WarmPilotRules,primary:key,guards:[],warmupPolicy:1},summary:{attempts:1,comparisons:[]}};
    const output={warmup:1,warmupTrace:[{[key]:1}],metrics:{[key]:1}},input={plan:p,blocks:[{block:0,problems:[],outputs:{[key]:output}}]};
    const expected=JSON.stringify(summarizeGh51WarmPilot(input).blockStatus)+'\n',actual=run('warm-block-status',JSON.stringify(input));
    assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,expected);
    const encoded=JSON.stringify(input),group=JSON.stringify(key),outputText=JSON.stringify(output);
    const duplicate=encoded.replace(`"outputs":{${group}:${outputText}}`,`"outputs":{${group}:null,${group}:${outputText}}`);
    assert.notEqual(duplicate,encoded);
    const expectedDuplicate=JSON.stringify(summarizeGh51WarmPilot(JSON.parse(duplicate)).blockStatus)+'\n',actualDuplicate=run('warm-block-status',duplicate);
    assert.equal(actualDuplicate.status,0,actualDuplicate.stderr);assert.equal(actualDuplicate.stdout,expectedDuplicate);
  }
  const rules=gh51WarmPilotPlanRules(),input=JSON.stringify(rules).replace('"primary":"frame-ms"','"primary":"wrong","prim\\u0061ry":"frame-ms"');
  assert.ok(isDeepStrictEqual(JSON.parse(input),rules));const result=run('warm-rules',input);assert.equal(result.status,0,result.stderr);
});

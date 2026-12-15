import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
const run=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-attempt-samples'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});

test('GH-190 attempt samples match JS for all group orders and state changes',()=>{
  const states=new Set();
  for(let attempt=0;attempt<6;attempt++) {
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`));
    const base={plan,series:plan.series[0],attempt,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
    const cases=[['valid',structuredClone(base)]];
    for(const status of ['not-run','exit-failed','timeout',null,true,[],{}])for(const index of [0,1,2]) {
      const input=structuredClone(base);input.processRecords[index].status=status;input.processRecords[index].errorCode=['x',null,1];cases.push([`status/${index}/${JSON.stringify(status)}`,input]);
    }
    for(const [field,value] of [['warmup',99],['replayPass',false],['hasPixels',false],['frameSha256','a'.repeat(64)],['sourceClean',false]]) {
      const input=structuredClone(base),record=input.processRecords[0],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
      data[field]=value;record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');cases.push([field,input]);
    }
    for(const value of [null,true,'x',[],-1,0,1e-7]) {
      const input=structuredClone(base),record=input.processRecords[0],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
      data.metrics['frame-ms']=value;record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');cases.push([`metric/${JSON.stringify(value)}`,input]);
    }
    cases.push(['isolation',{...structuredClone(base),isolationAfter:'changed'}]);
    cases.push(['fixed',{...structuredClone(base),fixedAfter:{...ev.fixedAfter,external:'changed'}}]);
    for(const [label,input] of cases) {
      const expected=classifyGh51FormalAttempt(input.plan,input.series,attempt,input).samples;
      for(const sample of expected)states.add(sample.status);
      const actual=run(input);assert.equal(actual.status,0,`${attempt}/${label}: ${actual.stderr}`);
      assert.equal(actual.stdout,JSON.stringify(expected)+'\n',`${attempt}/${label}`);
    }
    const swapped=structuredClone(base);[swapped.processRecords[0],swapped.processRecords[1]]=[swapped.processRecords[1],swapped.processRecords[0]];
    assert.throws(()=>classifyGh51FormalAttempt(swapped.plan,swapped.series,attempt,swapped));
    const rejected=run(swapped);assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
  }
  for(const status of ['ok','failed','excluded','missing'])assert.ok(states.has(status),status);
});

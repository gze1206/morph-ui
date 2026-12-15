import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

const run=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-attempt-validity'],{input,encoding:'utf8',timeout:30000});
const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));

test('GH-190 attempt validity combines process, collector, frame and environment against JS',()=>{
  for(const attempt of [0,1]) {
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`));
    const base={plan,series:plan.series[0],attempt,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
    const cases=[['valid',structuredClone(base)]];
    for(const status of ['not-run','exit-failed','timeout',null,true,[],{}])for(const index of [0,1,2]) {
      const value=structuredClone(base);value.processRecords[index].status=status;cases.push([`status/${index}/${JSON.stringify(status)}`,value]);
    }
    for(const [field,value] of [['warmup',99],['replayPass',false],['hasPixels',false],['frameSha256','a'.repeat(64)],['sourceClean',false]])for(const index of [0,1,2]) {
      const input=structuredClone(base),record=input.processRecords[index],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
      data[field]=value;record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');cases.push([`${field}/${index}`,input]);
    }
    for(const fixedAfter of [null,{...ev.fixedAfter,source:'dirty'}, {...ev.fixedAfter,inputs:'changed'}])cases.push(['fixedAfter', {...structuredClone(base),fixedAfter}]);
    cases.push(['isolation', {...structuredClone(base),isolationAfter:'changed'}]);
    const combined=structuredClone(base);combined.processRecords[0].status='not-run';combined.isolationAfter='changed';combined.fixedAfter={...ev.fixedAfter,external:'changed'};cases.push(['combined',combined]);
    for(const [label,input] of cases) {
      const result=classifyGh51FormalAttempt(input.plan,input.series,input.attempt,input);
      const expected={blockValid:result.blockValid,invalidReasons:result.invalidReasons,stop:result.stop};
      const actual=run(JSON.stringify(input));
      assert.equal(actual.status,0,`${attempt}/${label}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n',`${attempt}/${label}`);
    }
    const swapped=structuredClone(base);[swapped.processRecords[0],swapped.processRecords[1]]=[swapped.processRecords[1],swapped.processRecords[0]];
    assert.throws(()=>classifyGh51FormalAttempt(swapped.plan,swapped.series,swapped.attempt,swapped));
    const rejected=run(JSON.stringify(swapped));assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
  }
});

test('GH-190 attempt validity rejects unsupported decoding and boundary inputs',()=>{
  const ev=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const base={plan,series:plan.series[0],attempt:0,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  for(const value of [null,[],true,'invalid!',undefined]) {
    const input=structuredClone(base);input.processRecords[0].stdoutBase64=value;
    const actual=run(JSON.stringify(input));assert.equal(actual.status,1,JSON.stringify(value));assert.equal(actual.stderr.trim(),'invalid-input');
  }
  for(const [depth,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<depth;i++)extra=[extra];
    const input={...base,extra},actual=run(JSON.stringify(input));assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(!accepted)assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

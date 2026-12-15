import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
const run=(operation,input)=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll',operation],{input,encoding:'utf8',timeout:30000,maxBuffer:32*1024*1024});
const fixture=attempt=>{const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`));return {plan:structuredClone(plan),series:plan.series[0],attempt,processRecords:structuredClone(ev.processRecords),isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};};
const classify=input=>classifyGh51FormalAttempt(input.plan,input.series,input.attempt,input);

test('GH-190 collectors match JS for six orders and process states',()=>{
  for(let attempt=0;attempt<6;attempt++) {
    const base=fixture(attempt),cases=[['valid',structuredClone(base)]];
    for(const status of ['not-run','exit-failed','timeout',null,true,[],{}])for(const index of [0,1,2]){const input=structuredClone(base);input.processRecords[index].status=status;cases.push([`status/${index}/${JSON.stringify(status)}`,input]);}
    for(const value of [undefined,null,true,false,0,'true',[],{},['x',null,1],['\ud800','\udc00']]) {
      const input=structuredClone(base),record=input.processRecords[0],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
      if(value===undefined){delete data.measurementReady;delete data.unverified;}else{data.measurementReady=value;data.unverified=value;}
      record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');cases.push([`collector/${JSON.stringify(value)}`,input]);
    }
    for(const [label,input] of cases) {
      const js=classify(input),actual=run('formal-attempt-collectors',JSON.stringify(input));
      assert.equal(actual.status,0,`${attempt}/${label}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(js.collectors)+'\n',`${attempt}/${label}`);
    }
  }
});

test('GH-190 non-wrapper readiness matches JS and rejects non-string unverified entries',()=>{
  const base=fixture(0);base.plan.target.workload='hud';
  for(const ready of [undefined,null,true,false,0,'true',[],{}])for(const unverified of [undefined,null,[],['a'],['b','a','a'],['\ud800','\udc00','é'],[null],[1],[{}]]) {
    const input=structuredClone(base);
    for(const record of input.processRecords){const data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));data.workload='hud';if(ready===undefined)delete data.measurementReady;else data.measurementReady=ready;if(unverified===undefined)delete data.unverified;else data.unverified=unverified;record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
    const js=classify(input),actual=run('formal-attempt-readiness',JSON.stringify(input));
    const supported=!Array.isArray(unverified)||unverified.every(x=>typeof x==='string');
    assert.equal(actual.status,supported?0:1,`${JSON.stringify(ready)}/${JSON.stringify(unverified)}: ${actual.stderr}`);
    if(supported)assert.equal(actual.stdout,JSON.stringify(js.readiness)+'\n');else assert.equal(actual.stderr.trim(),'invalid-input');
  }
  const wrappers=fixture(0);assert.doesNotThrow(()=>classify(wrappers));const rejected=run('formal-attempt-readiness',JSON.stringify(wrappers));assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
});

test('GH-190 collectors retain depth and stdin limits',()=>{
  const input=fixture(0),expected=JSON.stringify(classify(input).collectors)+'\n',json=JSON.stringify(input);
  const limit=8*1024*1024,padded=json+' '.repeat(limit-Buffer.byteLength(json));
  const accepted=run('formal-attempt-collectors',padded);assert.equal(accepted.status,0,accepted.stderr);assert.equal(accepted.stdout,expected);
  const rejected=run('formal-attempt-collectors',padded+' ');assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
  for(const [depth,ok] of [[255,true],[256,false]]){let extra=null;for(let i=0;i<depth;i++)extra=[extra];const actual=run('formal-attempt-collectors',JSON.stringify({...input,extra}));assert.equal(actual.status,ok?0:1,actual.stderr);if(ok)assert.equal(actual.stdout,expected);else assert.equal(actual.stderr.trim(),'depth-limit');}
});

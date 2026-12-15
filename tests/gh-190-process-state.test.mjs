import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';
import {gh51BlockProblems} from '../tools/gh51-summary.mjs';

// GH-190: process state, cleanup and sample status against the real JS classifier.
test('GH-190 process state and cleanup cross product matches JS',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  for(const block of [0,1]) {
    const evidence=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${block}.jsonl.processes.json`));
    for(const status of ['ok','not-run','exit-failed','timeout',null,true,'other',[],{},undefined]) for(const cleanup of ['confirmed','not-started','unverified',null,[],undefined]) for(const method of ['windows-job','process-group']) {
      const records=structuredClone(evidence.processRecords),record=records[0],isolation={...evidence.isolation,method};
      if(status===undefined)delete record.status;else record.status=status;
      if(cleanup===undefined)delete record.treeCleanup;else record.treeCleanup=cleanup;
      record.errorCode='X';
      const js=classifyGh51FormalAttempt(plan,plan.series[0],block,{processRecords:records,isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
      const prefix=record.group+': ',reason=js.invalidReasons.find(x=>x.startsWith(prefix));
      const expected={cleanupUnconfirmed:js.stop==='process cleanup not confirmed',reason:reason?reason.slice(prefix.length):null,kind:js.samples.find(x=>x.group===record.group).status};
      const input={record,isolation};
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-process-state'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
      assert.equal(actual.status,0,`${block}/${String(status)}/${String(cleanup)}/${method}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
    }
  }
});

test('GH-190 shared block problem conversion rejects noncallable toString',()=>{
  for(const value of [{toString:1},[[{toString:null}]]]) {
    const evidence={isolationAfter:value};
    assert.throws(()=>gh51BlockProblems(evidence),TypeError);
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-problems'],{input:JSON.stringify(evidence),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

test('GH-190 process state follows JS object primitive conversion',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  const evidence=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  for(const field of ['toString','valueOf','Symbol.toPrimitive']) for(const value of [1,'x',{},null]) for(const nested of [false,true]) for(const context of ['status','errorCode']) {
    const records=structuredClone(evidence.processRecords),record=records[0],item={[field]:value},object=nested?[['prefix',item]]:item;
    if(context==='status')record.status=object;else {record.status='not-run';record.errorCode=object;}
    let expected=null,failed=false;
    try {
      const js=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
      const prefix=record.group+': ',reason=js.invalidReasons.find(x=>x.startsWith(prefix));
      expected={cleanupUnconfirmed:js.stop==='process cleanup not confirmed',reason:reason?reason.slice(prefix.length):null,kind:js.samples.find(x=>x.group===record.group).status};
    } catch(error) {assert.ok(error instanceof TypeError);failed=true;}
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-process-state'],{input:JSON.stringify({record,isolation:evidence.isolation}),encoding:'utf8',timeout:30000});
    const label=`${field}/${JSON.stringify(value)}/${nested}/${context}`;
    assert.equal(actual.status,failed?1:0,`${label}: ${actual.stderr}`);
    if(failed)assert.equal(actual.stderr.trim(),'invalid-input',label);else assert.equal(actual.stdout,JSON.stringify(expected)+'\n',label);
  }
});

test('GH-190 process state preserves duplicate keys and boundary values',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  const evidence=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const original=evidence.processRecords[0],isolation=evidence.isolation;
  const cases=[
    JSON.stringify({...original,status:'not-run',errorCode:'\ud800'}),
    JSON.stringify({...original,status:'not-run',errorCode:'\udc00'}),
    JSON.stringify({...original,status:'not-run',errorCode:[null,1,'x']}),
    JSON.stringify({...original,status:'not-run',errorCode:{x:1}}),
    JSON.stringify(original).replace('"status":"ok"','"status":"not-run","sta\\u0074us":"ok"'),
    JSON.stringify(original).replace('"status":"ok"','"sta\\u0074us":"ok","status":"not-run"'),
    JSON.stringify(original).replace('"status":"ok"','"status":1e400'),
  ];
  for(const raw of cases) {
    const record=JSON.parse(raw),records=structuredClone(evidence.processRecords);records[0]=record;
    const js=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:records,isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
    const prefix=record.group+': ',reason=js.invalidReasons.find(x=>x.startsWith(prefix));
    const expected={cleanupUnconfirmed:js.stop==='process cleanup not confirmed',reason:reason?reason.slice(prefix.length):null,kind:js.samples.find(x=>x.group===record.group).status};
    const input=`{"record":${raw},"isolation":${JSON.stringify(isolation)}}`;
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-process-state'],{input,encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
  }
  for(const [depth,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<depth;i++)extra=[extra];
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-process-state'],{input:JSON.stringify({record:original,isolation,extra}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted)assert.equal(actual.stdout,'{"cleanupUnconfirmed":false,"reason":null,"kind":"ok"}\n');else assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

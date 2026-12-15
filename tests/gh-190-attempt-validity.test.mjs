import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

const run=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-attempt-validity'],{input,encoding:'utf8',timeout:30000});
const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));

test('GH-190 all six registered group permutations match JS',()=>{
  for(let attempt=0;attempt<6;attempt++) {
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`));
    const input={plan,series:plan.series[0],attempt,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
    const result=classifyGh51FormalAttempt(plan,input.series,attempt,input),expected={blockValid:result.blockValid,invalidReasons:result.invalidReasons,stop:result.stop};
    const actual=run(JSON.stringify(input));assert.equal(actual.status,0,`${attempt}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
  }
});

test('GH-190 rejects JS readiness sort exceptions without rejecting valid conversions',()=>{
  const ev=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const base={plan:structuredClone(plan),series:plan.series[0],attempt:0,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  base.plan.target.workload='x';
  for(const value of [{toString:null},{toString:1},{valueOf:1},{'Symbol.toPrimitive':null},[[{toString:null}]],null,'same',1])for(const count of [1,2]) {
    const input=structuredClone(base);
    for(let i=0;i<3;i++) {
      const record=input.processRecords[i],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
      data.workload='x';data.unverified=i===0?[value]:count===1?[]:['other'];
      record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');
    }
    let expected,threw=false;try{const result=classifyGh51FormalAttempt(input.plan,input.series,input.attempt,input);expected={blockValid:result.blockValid,invalidReasons:result.invalidReasons,stop:result.stop};}catch(error){assert.ok(error instanceof TypeError);threw=true;}
    const actual=run(JSON.stringify(input));
    assert.equal(actual.status,threw?1:0,`${JSON.stringify(value)}/${count}: ${actual.stderr}`);
    if(threw)assert.equal(actual.stderr.trim(),'invalid-input');else assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
  }
  const wrapped=structuredClone(base);wrapped.plan.target.workload='wrappers';
  for(let i=0;i<3;i++) {
    const record=wrapped.processRecords[i],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
    data.workload='wrappers';data.unverified=i===0?[{toString:null}]:['other'];record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');
  }
  const js=classifyGh51FormalAttempt(wrapped.plan,wrapped.series,wrapped.attempt,wrapped);
  const actual=run(JSON.stringify(wrapped));assert.equal(actual.status,0,actual.stderr);
  assert.equal(actual.stdout,JSON.stringify({blockValid:js.blockValid,invalidReasons:js.invalidReasons,stop:js.stop})+'\n');
});

test('GH-190 documents missing warmup as an explicit rejection',()=>{
  const ev=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const series=structuredClone(plan.series[0]);delete series.warmup;
  const input={plan,series,attempt:0,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  const js=classifyGh51FormalAttempt(plan,series,0,input);
  assert.equal(js.invalidReasons.filter(x=>x.includes('warm-up count does not match the series')).length,3);
  const actual=run(JSON.stringify(input));assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');
});

test('GH-190 missing-field table agrees with JS or documented rejection',()=>{
  const ev=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const base={plan,series:plan.series[0],attempt:0,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  const paths=['plan','series','attempt','processRecords','isolation','isolationAfter','fixedAfter','plan.fixed','plan.groups','plan.metrics','plan.target','plan.target.engine','plan.target.workload','plan.target.stage','series.warmup','processRecords.0.group','processRecords.0.status','processRecords.0.treeCleanup','processRecords.0.stdoutBase64','isolation.method'];
  const supported=new Set(['isolationAfter','fixedAfter','processRecords.0.status','processRecords.0.treeCleanup','isolation.method']);
  for(const path of paths) {
    const input=structuredClone(base),parts=path.split('.');let parent=input;
    for(const part of parts.slice(0,-1))parent=parent[part];delete parent[parts.at(-1)];
    let expected=null,jsThrew=false;
    try {const result=classifyGh51FormalAttempt(input.plan,input.series,input.attempt,input);expected={blockValid:result.blockValid,invalidReasons:result.invalidReasons,stop:result.stop};}catch{jsThrew=true;}
    const actual=run(JSON.stringify(input));
    if(supported.has(path)) {assert.equal(jsThrew,false,path);assert.equal(actual.status,0,`${path}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n',path);}
    else {assert.equal(actual.status,1,path);assert.equal(actual.stderr.trim(),'invalid-input',path);}
  }
});

test('GH-190 raw duplicates, numbers and state-by-order agree with JS',()=>{
  for(let attempt=0;attempt<6;attempt++) {
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`));
    const base={plan,series:plan.series[0],attempt,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
    const cases=[];
    for(const status of ['ok','not-run','timeout']) {const input=structuredClone(base);input.processRecords[0].status=status;cases.push([`status/${status}`,input]);}
    for(const token of ['-0','1e21','1e-7']) {
      const input=structuredClone(base),record=input.processRecords[0],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
      data.metrics['frame-ms']='__TOKEN__';const raw=JSON.stringify(data).replace('"__TOKEN__"',token);
      record.stdoutBase64=Buffer.from(raw).toString('base64');cases.push([`number/${token}`,input]);
    }
    for(const order of ['valid-last','invalid-last']) {
      const input=structuredClone(base),record=input.processRecords[0],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
      const value=JSON.stringify(data.warmup),raw=JSON.stringify(data).replace(`"warmup":${value}`,order==='valid-last'?`"warmup":999,"war\\u006dup":${value}`:`"warmup":${value},"war\\u006dup":999`);
      assert.notEqual(raw,JSON.stringify(data));record.stdoutBase64=Buffer.from(raw).toString('base64');cases.push([`duplicate/${order}`,input]);
    }
    for(const [label,input] of cases) {
      const js=classifyGh51FormalAttempt(input.plan,input.series,input.attempt,input),expected={blockValid:js.blockValid,invalidReasons:js.invalidReasons,stop:js.stop};
      const actual=run(JSON.stringify(input));assert.equal(actual.status,0,`${attempt}/${label}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n',`${attempt}/${label}`);
    }
  }
});

test('GH-190 large metric objects are repeatedly queried within the limit',()=>{
  const ev=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const input={plan:structuredClone(plan),series:plan.series[0],attempt:0,processRecords:structuredClone(ev.processRecords),isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  const extra=Array.from({length:1000},(_,i)=>({name:`metric-${i}-${'x'.repeat(490)}`,unit:'ms',direction:'lower-is-better'}));
  input.plan.metrics.push(...extra);
  for(const record of input.processRecords){const data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));for(const metric of extra)data.metrics[metric.name]=1;record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
  const js=classifyGh51FormalAttempt(input.plan,input.series,0,input),expected={blockValid:js.blockValid,invalidReasons:js.invalidReasons,stop:js.stop},json=JSON.stringify(input);
  assert.ok(Buffer.byteLength(json)>2_000_000 && Buffer.byteLength(json)<8*1024*1024);
  const start=performance.now(),actual=run(json);const elapsed=performance.now()-start;
  assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');assert.ok(elapsed<10000,`${elapsed} ms`);
  console.log(`attempt-validity bytes=${Buffer.byteLength(json)} metrics=${input.plan.metrics.length} elapsed_ms=${Math.round(elapsed)}`);
});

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
    for(const field of ['warmup','replayPass','hasPixels','frameSha256'])for(const value of [null,true,'x',[],{},undefined]) {
      const input=structuredClone(base),record=input.processRecords[0],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
      if(value===undefined)delete data[field];else data[field]=value;
      record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');cases.push([`${field}/${JSON.stringify(value)}`,input]);
    }
    for(const key of ['\ud800','\udc00']) {
      const input=structuredClone(base),record=input.processRecords[0],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
      data.metrics[key]=1;record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');cases.push([`surrogate/${JSON.stringify(key)}`,input]);
    }
    for(const fixedAfter of [null,{...ev.fixedAfter,source:'dirty'}, {...ev.fixedAfter,inputs:'changed'}])cases.push(['fixedAfter', {...structuredClone(base),fixedAfter}]);
    cases.push(['isolation', {...structuredClone(base),isolationAfter:'changed'}]);
    const combined=structuredClone(base);combined.processRecords[0].status='not-run';combined.isolationAfter='changed';combined.fixedAfter={...ev.fixedAfter,external:'changed'};cases.push(['combined',combined]);
    const validitySeen=new Set(),stopSeen=new Set();
    for(const [label,input] of cases) {
      const result=classifyGh51FormalAttempt(input.plan,input.series,input.attempt,input);
      const expected={blockValid:result.blockValid,invalidReasons:result.invalidReasons,stop:result.stop};
      validitySeen.add(expected.blockValid);stopSeen.add(expected.stop);
      const actual=run(JSON.stringify(input));
      assert.equal(actual.status,0,`${attempt}/${label}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n',`${attempt}/${label}`);
    }
    assert.deepEqual([...validitySeen].sort(),[false,true]);
    assert.ok(stopSeen.has(null));assert.ok(stopSeen.has('process cleanup not confirmed'));assert.ok(stopSeen.has('fixed source, inputs or external files changed'));
    const swapped=structuredClone(base);[swapped.processRecords[0],swapped.processRecords[1]]=[swapped.processRecords[1],swapped.processRecords[0]];
    assert.throws(()=>classifyGh51FormalAttempt(swapped.plan,swapped.series,swapped.attempt,swapped));
    const rejected=run(JSON.stringify(swapped));assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
  }
});

test('GH-190 attempt validity rejects unsupported decoding and boundary inputs',()=>{
  const ev=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const base={plan,series:plan.series[0],attempt:0,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  for(const value of [null,[],true,'invalid!','eyJ4IjoxfQ','eyJ4Ijoi__8ifQ',undefined]) {
    const input=structuredClone(base);input.processRecords[0].stdoutBase64=value;
    const actual=run(JSON.stringify(input));assert.equal(actual.status,1,JSON.stringify(value));assert.equal(actual.stderr.trim(),'invalid-input');
  }
  const unsupported=structuredClone(base);unsupported.plan.fixed=null;
  assert.doesNotThrow(()=>classifyGh51FormalAttempt(unsupported.plan,unsupported.series,unsupported.attempt,unsupported));
  const rejectedPlan=run(JSON.stringify(unsupported));assert.equal(rejectedPlan.status,1);assert.equal(rejectedPlan.stderr.trim(),'invalid-input');
  const badGroups=structuredClone(base);badGroups.plan.groups[0]=' bad';
  assert.throws(()=>classifyGh51FormalAttempt(badGroups.plan,badGroups.series,badGroups.attempt,badGroups));
  const rejectedGroups=run(JSON.stringify(badGroups));assert.equal(rejectedGroups.status,1);assert.equal(rejectedGroups.stderr.trim(),'invalid-input');
  for(const [depth,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<depth;i++)extra=[extra];
    const input={...base,extra},actual=run(JSON.stringify(input));assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(!accepted)assert.equal(actual.stderr.trim(),'depth-limit');
  }
  const json=JSON.stringify(base),limit=8*1024*1024,padded=json+' '.repeat(limit-Buffer.byteLength(json));
  const js=classifyGh51FormalAttempt(base.plan,base.series,base.attempt,base);
  const expected={blockValid:js.blockValid,invalidReasons:js.invalidReasons,stop:js.stop};
  const accepted=run(padded);assert.equal(accepted.status,0,accepted.stderr);assert.equal(accepted.stdout,JSON.stringify(expected)+'\n');
  const rejected=run(padded+' ');assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
});

test('GH-190 attempt rejects object string conversion exactly when JS throws',()=>{
  const ev=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const base={plan,series:plan.series[0],attempt:0,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  for(const field of ['toString','valueOf','Symbol.toPrimitive'])for(const value of [1,'x',{},null])for(const nested of [false,true]) {
    const input=structuredClone(base),item={[field]:value};input.processRecords[0].status=nested?[[item]]:item;
    let result,threw=false;try{result=classifyGh51FormalAttempt(input.plan,input.series,input.attempt,input);}catch(error){assert.ok(error instanceof TypeError);threw=true;}
    const actual=run(JSON.stringify(input));assert.equal(actual.status,threw?1:0,`${field}/${JSON.stringify(value)}/${nested}: ${actual.stderr}`);
    if(threw)assert.equal(actual.stderr.trim(),'invalid-input');else assert.equal(actual.stdout,JSON.stringify({blockValid:result.blockValid,invalidReasons:result.invalidReasons,stop:result.stop})+'\n');
  }
});

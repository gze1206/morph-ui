import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
const runRaw=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-attempt-samples'],{input,encoding:'utf8',timeout:30000,maxBuffer:32*1024*1024});
const run=input=>runRaw(JSON.stringify(input));

test('GH-190 attempt samples match JS for all group orders and state changes',()=>{
  const states=new Set();
  for(let attempt=0;attempt<6;attempt++) {
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`));
    const base={plan,series:plan.series[0],attempt,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
    const cases=[['valid',structuredClone(base)]];
    for(const status of ['not-run','exit-failed','timeout',null,true,[],{}])for(const index of [0,1,2]) {
      const input=structuredClone(base);input.processRecords[index].status=status;input.processRecords[index].errorCode=['x',null,1];cases.push([`status/${index}/${JSON.stringify(status)}`,input]);
    }
    for(const statuses of [['not-run','timeout','ok'],['timeout','ok','not-run'],['not-run','not-run','not-run']]) {
      const input=structuredClone(base);for(let i=0;i<3;i++)input.processRecords[i].status=statuses[i];cases.push([`combination/${statuses.join('/')}`,input]);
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

test('GH-190 sample string coercion exceptions agree with JS',()=>{
  const ev=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const base={plan,series:plan.series[0],attempt:0,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  for(const field of ['toString','valueOf','Symbol.toPrimitive'])for(const value of [1,'x',{},null])for(const context of ['status','errorCode']) {
    const input=structuredClone(base),record=input.processRecords[0],object={[field]:value};
    if(context==='status')record.status=object;else {record.status='not-run';record.errorCode=object;}
    let expected,threw=false;try{expected=classifyGh51FormalAttempt(input.plan,input.series,input.attempt,input).samples;}catch(error){assert.ok(error instanceof TypeError);threw=true;}
    const actual=run(input);assert.equal(actual.status,threw?1:0,`${field}/${context}/${JSON.stringify(value)}: ${actual.stderr}`);
    if(threw)assert.equal(actual.stderr.trim(),'invalid-input');else assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
  }
});

test('GH-190 large sample metric set matches JS within ten seconds',()=>{
  const ev=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const input={plan:structuredClone(plan),series:plan.series[0],attempt:0,processRecords:structuredClone(ev.processRecords),isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  const extra=Array.from({length:1000},(_,i)=>({name:`metric-${i}-${'x'.repeat(490)}`,unit:'ms',direction:'lower-is-better'}));input.plan.metrics.push(...extra);
  for(const record of input.processRecords){const data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));for(const metric of extra)data.metrics[metric.name]=1;record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
  const expected=classifyGh51FormalAttempt(input.plan,input.series,0,input).samples,json=JSON.stringify(input);
  assert.ok(Buffer.byteLength(json)>2_000_000&&Buffer.byteLength(json)<8*1024*1024);
  const started=performance.now(),actual=runRaw(json),elapsed=performance.now()-started;
  assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');assert.ok(elapsed<10000,`${elapsed} ms`);
  console.log(`attempt-samples bytes=${Buffer.byteLength(json)} metrics=${input.plan.metrics.length} elapsed_ms=${Math.round(elapsed)}`);
});

test('GH-190 many missing metrics retain JS failure bytes within ten seconds',()=>{
  const ev=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const input={plan:structuredClone(plan),series:plan.series[0],attempt:0,processRecords:structuredClone(ev.processRecords),isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  input.plan.metrics.push(...Array.from({length:500},(_,i)=>({name:`missing-${i}`,unit:'ms',direction:'lower-is-better'})));
  const expected=JSON.stringify(classifyGh51FormalAttempt(input.plan,input.series,0,input).samples)+'\n';
  assert.ok(Buffer.byteLength(expected)>10_000_000,'missing metric reasons must produce large output');
  const start=performance.now(),actual=run(input),elapsed=performance.now()-start;
  assert.equal(actual.status,0,actual.stderr);assert.ok(elapsed<10000,`${elapsed} ms`);
  const sha=value=>createHash('sha256').update(value).digest('hex');
  assert.equal(Buffer.byteLength(actual.stdout),Buffer.byteLength(expected));assert.equal(sha(actual.stdout),sha(expected));
  console.log(`attempt-samples missing=500 output_bytes=${Buffer.byteLength(expected)} elapsed_ms=${Math.round(elapsed)}`);
});

test('GH-190 sample recomputation covers raw keys, numeric boundaries and unsupported inputs',()=>{
  const ev=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const base={plan,series:plan.series[0],attempt:0,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  const cases=[];
  for(const name of ['\ud800','\udc00'])for(const present of [true,false]) {
    const input=structuredClone(base);input.plan.metrics.push({name,unit:'ms',direction:'lower-is-better'});
    for(const record of input.processRecords){const data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));if(present)data.metrics[name]=1;record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
    cases.push([`key/${JSON.stringify(name)}/${present}`,input]);
  }
  for(const token of ['-0','1e21','1e-7']) {
    const input=structuredClone(base),record=input.processRecords[0],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
    data.metrics['frame-ms']='__TOKEN__';record.stdoutBase64=Buffer.from(JSON.stringify(data).replace('"__TOKEN__"',token)).toString('base64');cases.push([`number/${token}`,input]);
  }
  for(const order of ['valid-last','invalid-last']) {
    const input=structuredClone(base),record=input.processRecords[0],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
    const value=JSON.stringify(data.warmup),original=JSON.stringify(data),raw=original.replace(`"warmup":${value}`,order==='valid-last'?`"warmup":999,"war\\u006dup":${value}`:`"warmup":${value},"war\\u006dup":999`);
    assert.notEqual(raw,original);record.stdoutBase64=Buffer.from(raw).toString('base64');cases.push([`duplicate/${order}`,input]);
  }
  for(const [label,input] of cases) {
    const expected=classifyGh51FormalAttempt(input.plan,input.series,input.attempt,input).samples,actual=run(input);
    assert.equal(actual.status,0,`${label}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n',label);
  }
  for(const value of [null,[],true,'invalid!','eyJ4IjoxfQ',undefined]) {
    const input=structuredClone(base);input.processRecords[0].stdoutBase64=value;
    const actual=run(input);assert.equal(actual.status,1,JSON.stringify(value));assert.equal(actual.stderr.trim(),'invalid-input');
  }
  for(const path of ['cache','unit']) {
    const input=structuredClone(base);if(path==='cache')delete input.series.cache;else delete input.plan.metrics[0].unit;
    assert.doesNotThrow(()=>classifyGh51FormalAttempt(input.plan,input.series,input.attempt,input));
    const actual=run(input);assert.equal(actual.status,1,path);assert.equal(actual.stderr.trim(),'invalid-input');
  }
  for(const [depth,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<depth;i++)extra=[extra];
    const actual=run({...base,extra});assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(!accepted)assert.equal(actual.stderr.trim(),'depth-limit');
  }
  const json=JSON.stringify(base),atLimit=json+' '.repeat(8*1024*1024-Buffer.byteLength(json));
  const expected=classifyGh51FormalAttempt(plan,base.series,0,base).samples;
  const accepted=runRaw(atLimit);assert.equal(accepted.status,0,accepted.stderr);assert.equal(accepted.stdout,JSON.stringify(expected)+'\n');
  const rejected=runRaw(atLimit+' ');assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
const run=(operation,input)=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll',operation],{input,encoding:'utf8',timeout:30000,maxBuffer:32*1024*1024});
const fixture=attempt=>{const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`));return {plan:structuredClone(plan),series:plan.series[0],attempt,processRecords:structuredClone(ev.processRecords),isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};};
const classify=input=>classifyGh51FormalAttempt(input.plan,input.series,input.attempt,input);

test('GH-190 status triples and stop priority match JS',()=>{
  const base=fixture(0),states=['ok','not-run','exit-failed'];
  for(const a of states)for(const b of states)for(const c of states)for(const changed of [false,true]){
    const input=structuredClone(base);[a,b,c].forEach((status,i)=>input.processRecords[i].status=status);
    if(changed)input.fixedAfter={...input.fixedAfter,source:'dirty'};
    const js=classify(input),json=JSON.stringify(input),collectors=run('formal-attempt-collectors',json),validity=run('formal-attempt-validity',json);
    const label=`${a}/${b}/${c}/changed=${changed}`;
    assert.equal(collectors.status,0,`${label}: ${collectors.stderr}`);assert.equal(collectors.stdout,JSON.stringify(js.collectors)+'\n',label);
    assert.equal(validity.status,0,`${label}: ${validity.stderr}`);assert.equal(validity.stdout,JSON.stringify({blockValid:js.blockValid,invalidReasons:js.invalidReasons,stop:js.stop})+'\n',label);
  }
});

test('GH-190 collector non-string values and coercion failures follow JS or reject explicitly',()=>{
  const base=fixture(0);base.plan.target.workload='hud';
  const values=[[-0,1e21,1e-7],[{toString:1}],[{toString:null}],[{valueOf:1}],[{toString:'x',valueOf:{}}],[{'\ud800':1}],[{'\udc00':1}],[[{toString:null}]]];
  for(const value of values){
    const input=structuredClone(base);
    for(let i=0;i<3;i++){const record=input.processRecords[i],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));data.workload='hud';data.unverified=i===0?value:['other'];record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
    let js;try{js=classify(input);}catch(e){assert.ok(e instanceof TypeError);}
    const json=JSON.stringify(input),actual=run('formal-attempt-collectors',json),readiness=run('formal-attempt-readiness',json);
    if(js){assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(js.collectors)+'\n');}else{assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');}
    assert.equal(readiness.status,1);assert.equal(readiness.stderr.trim(),'invalid-input');
  }
});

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
  for(const status of ['ok','not-run','exit-failed']){const wrappers=fixture(0);wrappers.processRecords[0].status=status;const js=classify(wrappers);assert.equal(js.readiness.method,'compareWrapperGroups');const rejected=run('formal-attempt-readiness',JSON.stringify(wrappers));assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');}
  for(const mutation of ['isolation','not-run']) {
    const input=structuredClone(base);for(const record of input.processRecords){const data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));data.workload='hud';data.measurementReady=true;data.unverified=['z','a'];record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
    if(mutation==='isolation')input.isolationAfter='changed';else input.processRecords[0].status='not-run';
    const js=classify(input),actual=run('formal-attempt-readiness',JSON.stringify(input));
    assert.equal(js.blockValid,false,mutation);assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(js.readiness)+'\n');
  }
  for(const value of [{toString:null},[[{toString:1}]]]) {
    const input=structuredClone(base);for(let i=0;i<3;i++){const record=input.processRecords[i],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));data.workload='hud';data.unverified=i===0?[value]:['other'];record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
    assert.throws(()=>classify(input),TypeError);
    for(const operation of ['formal-attempt-collectors','formal-attempt-readiness']){const actual=run(operation,JSON.stringify(input));assert.equal(actual.status,1,operation);assert.equal(actual.stderr.trim(),'invalid-input');}
  }
});

test('GH-190 collectors retain depth and stdin limits',()=>{
  const input=fixture(0),expected=JSON.stringify(classify(input).collectors)+'\n',json=JSON.stringify(input);
  const limit=8*1024*1024,padded=json+' '.repeat(limit-Buffer.byteLength(json));
  const accepted=run('formal-attempt-collectors',padded);assert.equal(accepted.status,0,accepted.stderr);assert.equal(accepted.stdout,expected);
  const rejected=run('formal-attempt-collectors',padded+' ');assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
  for(const [depth,ok] of [[255,true],[256,false]]){let extra=null;for(let i=0;i<depth;i++)extra=[extra];const actual=run('formal-attempt-collectors',JSON.stringify({...input,extra}));assert.equal(actual.status,ok?0:1,actual.stderr);if(ok)assert.equal(actual.stdout,expected);else assert.equal(actual.stderr.trim(),'depth-limit');}
  const nonWrapper=fixture(0);nonWrapper.plan.target.workload='hud';
  for(const record of nonWrapper.processRecords){const data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));data.workload='hud';record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
  const readiness=JSON.stringify(classify(nonWrapper).readiness)+'\n',text=JSON.stringify(nonWrapper),atLimit=text+' '.repeat(limit-Buffer.byteLength(text));
  const readyAtLimit=run('formal-attempt-readiness',atLimit);assert.equal(readyAtLimit.status,0,readyAtLimit.stderr);assert.equal(readyAtLimit.stdout,readiness);
  const readyOver=run('formal-attempt-readiness',atLimit+' ');assert.equal(readyOver.status,1);assert.equal(readyOver.stderr.trim(),'invalid-input');
});

test('GH-190 large collector metrics and readiness arrays match JS within ten seconds',()=>{
  const input=fixture(0);input.plan.target.workload='hud';
  const metrics=Array.from({length:1000},(_,i)=>({name:`metric-${i}-${'x'.repeat(250)}`,unit:'ms',direction:'lower-is-better'}));
  input.plan.metrics.push(...metrics);
  for(const record of input.processRecords){const data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));data.workload='hud';data.measurementReady=true;data.unverified=metrics.map(item=>item.name);for(const metric of metrics)data.metrics[metric.name]=1;record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
  const json=JSON.stringify(input);
  const jsStarted=performance.now(),js=spawnSync(process.execPath,['--input-type=module','-e',`import {classifyGh51FormalAttempt as classify} from './tools/gh51-formal.mjs'; let s=''; for await (const c of process.stdin) s+=c; const x=JSON.parse(s); process.stdout.write(JSON.stringify(classify(x.plan,x.series,x.attempt,x).readiness)+'\\n');`],{input:json,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024}),jsElapsed=performance.now()-jsStarted;
  assert.equal(js.status,0,js.stderr);assert.ok(jsElapsed<10000,`JS ${jsElapsed} ms`);const expected=js.stdout;
  assert.ok(Buffer.byteLength(json)>2_000_000&&Buffer.byteLength(json)<8*1024*1024);
  const started=performance.now(),actual=run('formal-attempt-readiness',json),elapsed=performance.now()-started;
  assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,expected);assert.ok(elapsed<10000,`${elapsed} ms`);
  console.log(`attempt-readiness bytes=${Buffer.byteLength(json)} metrics=${input.plan.metrics.length} js_ms=${Math.round(jsElapsed)} fsharp_ms=${Math.round(elapsed)}`);
});

test('GH-190 short keys and large arrays match JS within ten seconds on both paths',()=>{
  const input=fixture(0);input.plan.target.workload='hud';
  const metrics=Array.from({length:1500},(_,i)=>({name:`m${i}`,unit:'ms',direction:'lower-is-better'}));input.plan.metrics.push(...metrics);
  for(const record of input.processRecords){const data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));data.workload='hud';data.measurementReady=true;data.unverified=metrics.map(x=>x.name);for(let i=0;i<30000;i++)data.metrics[`k${i}`]=i;for(const metric of metrics)data.metrics[metric.name]=1;record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
  const json=JSON.stringify(input);assert.ok(Buffer.byteLength(json)<8*1024*1024);
  const start=performance.now(),js=spawnSync(process.execPath,['--input-type=module','-e',`import {classifyGh51FormalAttempt as f} from './tools/gh51-formal.mjs';let s='';for await(const c of process.stdin)s+=c;const x=JSON.parse(s);process.stdout.write(JSON.stringify(f(x.plan,x.series,x.attempt,x).readiness)+'\\n');`],{input:json,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024}),jsMs=performance.now()-start;
  assert.equal(js.status,0,js.stderr);assert.ok(jsMs<10000,`JS ${jsMs} ms`);
  const startF=performance.now(),actual=run('formal-attempt-readiness',json),fMs=performance.now()-startF;assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,js.stdout);assert.ok(fMs<10000,`F# ${fMs} ms`);
  console.log(`short keys bytes=${Buffer.byteLength(json)} js_ms=${Math.round(jsMs)} fsharp_ms=${Math.round(fMs)}`);
});

test('GH-190 readiness uses last escaped keys and rejects bad string conversions',()=>{
  const base=fixture(0);base.plan.target.workload='hud';
  for(const order of ['true-last','false-last']) {
    const input=structuredClone(base);
    for(const record of input.processRecords) {
      const data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));data.workload='hud';data.measurementReady=true;data.unverified=['\ud800','a'];
      const original=JSON.stringify(data),raw=original.replace('"measurementReady":true',order==='true-last'?'"measurementReady":false,"measurement\\u0052eady":true':'"measurementReady":true,"measurement\\u0052eady":false');
      assert.notEqual(raw,original);record.stdoutBase64=Buffer.from(raw).toString('base64');
    }
    const js=classify(input);
    for(const [operation,expected] of [['formal-attempt-collectors',js.collectors],['formal-attempt-readiness',js.readiness]]) {
      const actual=run(operation,JSON.stringify(input));assert.equal(actual.status,0,`${order}/${operation}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
    }
  }
});

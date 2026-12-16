import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {compareWrapperGroups} from '../runtimes/threejs/gh51-wrapper-compare.js';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

const keys=['frame','events','hidden','replay','intervals','logical'];
const run=records=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-observations'],{input:JSON.stringify({records}),encoding:'utf8',timeout:10000});
const select=result=>Object.fromEntries(keys.map(key=>[key,result.checks[key]]));
const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
const evidence=i=>JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${i}.jsonl.processes.json`));
const decode=e=>e.processRecords.map(x=>JSON.parse(Buffer.from(x.stdoutBase64,'base64').toString('utf8')));
function compare(records,label){let js;try{js=select(compareWrapperGroups(records));}catch(error){assert.ok(error instanceof TypeError,`${label}: ${error}`);}const actual=run(records);if(js){assert.equal(actual.status,0,`${label}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(js)+'\n',label);}else{assert.equal(actual.status,1,label);assert.equal(actual.stderr.trim(),'invalid-input',label);}}

test('GH-190 archived observations compare JS; process status is checked only within JS',()=>{
  for(let attempt=0;attempt<6;attempt++)for(const state of ['ok','not-run','exit-failed','cleanup','invalid']){
    const ev=evidence(attempt),records=decode(ev),processRecords=structuredClone(ev.processRecords);if(state==='not-run')processRecords[0].status='not-run';if(state==='exit-failed')processRecords[0].status='exit-failed';if(state==='cleanup')processRecords[0].treeCleanup='unverified';if(state==='invalid')processRecords[0].stdoutBase64=Buffer.from('{invalid').toString('base64');
    const result=classifyGh51FormalAttempt(plan,plan.series[0],attempt,{...ev,processRecords}),wrapper=compareWrapperGroups(records);assert.equal(result.readiness.status,state==='ok'?wrapper.status:'not-compared');compare(records,`${attempt}/${state}`);
  }
});

test('GH-190 each observation changes false and true in both directions',()=>{
  const good=()=>['pass-off','pass-on','manual-optimized'].map(group=>({group,frameSha256:'a'.repeat(64),hasPixels:true,events:[{id:1}],visibleAfterHide:false,replayPass:true,prepareStart:'begin',logical:{initial:[{id:1,visible:true}],hidden:[{id:1,visible:false}]},unverified:[]}));
  for(const key of keys){
    const records=good();assert.equal(select(compareWrapperGroups(records))[key],true,key);compare(records,`${key}/true-before`);
    if(key==='frame')records[1].hasPixels=false;if(key==='events')records[1].events=[];if(key==='hidden')records[1].visibleAfterHide=true;if(key==='replay')records[1].replayPass=false;if(key==='intervals')records[1].prepareStart='different';if(key==='logical')records[1].logical.hidden[0].visible=true;
    assert.equal(select(compareWrapperGroups(records))[key],false,key);compare(records,`${key}/false`);
    records[1]=good()[1];assert.equal(select(compareWrapperGroups(records))[key],true,key);compare(records,`${key}/true-after`);
  }
});

test('GH-190 duplicate escaped keys and surrogate names in compared values match JS',()=>{
  const records=decode(evidence(0));for(const x of records){x.events=[{'\ud800':1,'\udc00':2,a:2}];x.logical={initial:[{'\ud800':1,visible:true}],hidden:[{'\udc00':2,visible:false}]};}
  const json=JSON.stringify({records}),raw=json.replace('"a":2','"a":1,"\\u0061":2');assert.notEqual(raw,json);
  const parsed=JSON.parse(raw),js=select(compareWrapperGroups(parsed.records)),actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-observations'],{input:raw,encoding:'utf8',timeout:10000});assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(js)+'\n');
});

test('GH-190 wrapper observations reject malformed group structures',()=>{
  const original=decode(evidence(0));for(const records of [[],original.slice(0,2),original.map(x=>({...x,group:'pass-off'}))]){assert.throws(()=>compareWrapperGroups(records));const actual=run(records);assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');}
});

test('GH-190 wrapper observations match JS for field and order mutations',()=>{
  const records=decode(evidence(0));
  for(const index of [0,1,2])for(const field of ['frameSha256','hasPixels','events','visibleAfterHide','replayPass','prepareStart','logical'])for(const value of [undefined,null,true,false,0,-0,1e21,1e-7,'',[],{},'x','\ud800']){
    const input=structuredClone(records);if(value===undefined)delete input[index][field];else input[index][field]=value;compare(input,`${index}/${field}/${JSON.stringify(value)}`);
  }
  for(const value of [[null],[{}],[{visible:false}],[{visible:true}],[],null,{},'x']){const input=structuredClone(records),baseline=input.find(x=>x.group==='pass-off');baseline.logical={initial:[{}],hidden:value};compare(input,`hidden/${JSON.stringify(value)}`);}
});

test('GH-190 wrapper observations honor input and depth limits with JS-equivalent output',()=>{
  const records=decode(evidence(0));records[0]['\ud800']=1;records[1]['\udc00']=2;
  const raw=JSON.stringify({records}),limit=8*1024*1024,padded=raw+' '.repeat(limit-Buffer.byteLength(raw)),invoke=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-observations'],{input,encoding:'utf8',timeout:10000});
  const accepted=invoke(padded);assert.equal(accepted.status,0,accepted.stderr);assert.equal(accepted.stdout,JSON.stringify(select(compareWrapperGroups(records)))+'\n');const rejected=invoke(padded+' ');assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
  for(const [depth,ok] of [[255,true],[256,false]]){let extra=null;for(let i=0;i<depth;i++)extra=[extra];const result=invoke(JSON.stringify({records,extra}));assert.equal(result.status,ok?0:1,result.stderr);if(!ok)assert.equal(result.stderr.trim(),'depth-limit');}
});

test('GH-190 wrapper observations preserve ordering and string conversion exceptions',()=>{
  const records=decode(evidence(0));
  for(const mutation of ['same-events','reordered-events','swap-logical','frame-throws','frame-array']){
    const input=structuredClone(records),baseline=input.find(x=>x.group==='pass-off');
    if(mutation==='same-events')for(const x of input)x.events=[{a:1,b:2}];
    if(mutation==='reordered-events'){for(const x of input)x.events=[{a:1,b:2}];input[1].events=[{b:2,a:1}];}
    if(mutation==='swap-logical'){const x=input[0].logical;input[0].logical=input[1].logical;input[1].logical=x;}
    if(mutation==='frame-throws')baseline.frameSha256={toString:null};
    if(mutation==='frame-array')baseline.frameSha256=[baseline.frameSha256];
    compare(input,mutation);
  }
});

test('GH-190 large wrapper observations match JS within ten seconds',()=>{
  const records=decode(evidence(0)),events=Array.from({length:10000},(_,i)=>({id:i,name:`item-${i}`}));
  for(const record of records)record.events=events;
  const raw=JSON.stringify({records});assert.ok(Buffer.byteLength(raw)<8*1024*1024);const start=performance.now(),actual=run(records);assert.ok(performance.now()-start<10000);assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(select(compareWrapperGroups(records)))+'\n');
});

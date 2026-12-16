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

test('GH-190 archived wrapper observations and formal classification match six orders',()=>{
  for(let attempt=0;attempt<6;attempt++)for(const state of ['ok','not-run','exit-failed','cleanup','invalid']){
    const ev=evidence(attempt),records=decode(ev),processRecords=structuredClone(ev.processRecords);if(state==='not-run')processRecords[0].status='not-run';if(state==='exit-failed')processRecords[0].status='exit-failed';if(state==='cleanup')processRecords[0].treeCleanup='unverified';if(state==='invalid')processRecords[0].stdoutBase64=Buffer.from('{invalid').toString('base64');
    const result=classifyGh51FormalAttempt(plan,plan.series[0],attempt,{...ev,processRecords}),wrapper=compareWrapperGroups(records);assert.equal(result.readiness.status,state==='ok'?wrapper.status:'not-compared');compare(records,`${attempt}/${state}`);
  }
});

test('GH-190 wrapper observations match JS for field and order mutations',()=>{
  const records=decode(evidence(0));
  for(const index of [0,1,2])for(const field of ['frameSha256','hasPixels','events','visibleAfterHide','replayPass','prepareStart','logical'])for(const value of [undefined,null,true,false,0,-0,1e21,1e-7,'',[],{},'x','\ud800']){
    const input=structuredClone(records);if(value===undefined)delete input[index][field];else input[index][field]=value;compare(input,`${index}/${field}/${JSON.stringify(value)}`);
  }
  for(const value of [[null],[{}],[{visible:false}],[{visible:true}],[],null,{},'x']){const input=structuredClone(records),baseline=input.find(x=>x.group==='pass-off');baseline.logical={initial:[{}],hidden:value};compare(input,`hidden/${JSON.stringify(value)}`);}
});

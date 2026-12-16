import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {compareWrapperGroups} from '../runtimes/threejs/gh51-wrapper-compare.js';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

const keys=['focus','hostFocus','assets'];
const select=result=>Object.fromEntries(keys.map(key=>[key,result.checks[key]]));
const run=records=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-applicability'],{input:JSON.stringify({records}),encoding:'utf8',timeout:10000});
function compare(records,label){let js;try{js=select(compareWrapperGroups(records));}catch(error){assert.ok(error instanceof TypeError,`${label}: ${error}`);}const actual=run(records);if(js){assert.equal(actual.status,0,`${label}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(js)+'\n',label);}else{assert.equal(actual.status,1,label);assert.equal(actual.stderr.trim(),'invalid-input',label);}}
const fixture=()=>['pass-off','pass-on','manual-optimized'].map(group=>({group,logical:{wrappers:null},unverified:['focus','asset-fallback']}));

test('GH-190 wrapper applicability matches JS for missing, partial and complete records',()=>{
  for(const key of keys)for(let mask=0;mask<8;mask++)for(const reverse of [false,true]){
    const records=fixture();for(let i=0;i<3;i++)if(mask&(1<<i)){if(key==='focus')records[i].notApplicable={focus:'reason'};if(key==='hostFocus')records[i].hostFocus={canvasAttached:true,forward:'gh51-after',backward:'gh51-before'};if(key==='assets'){records[i].assets={references:[]};records[i].notApplicable={'asset-fallback':'reason'};}}
    if(reverse)records.reverse();compare(records,`${key}/${mask}/${reverse}`);
  }
});

test('GH-190 applicability compares JS for field coercion and structural variations',()=>{
  for(const field of ['focus','hostFocus','assets','unverified'])for(const index of [0,1,2])for(const value of [undefined,null,true,false,0,'','focus','asset-fallback',[],{},['focus','asset-fallback']]){
    const records=fixture(),record=records[index];if(field==='focus'){record.notApplicable={};if(value!==undefined)record.notApplicable.focus=value;}else if(field==='hostFocus'){if(value!==undefined)record.hostFocus=value;}else if(field==='assets'){if(value!==undefined)record.assets=value;}else{if(value===undefined)delete record.unverified;else record.unverified=value;}
    compare(records,`${field}/${index}/${JSON.stringify(value)}`);
  }
  for(const invalid of [[],fixture().slice(0,2),fixture().map(x=>({...x,group:'pass-off'}))]){assert.throws(()=>compareWrapperGroups(invalid));const actual=run(invalid);assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');}
});

test('GH-190 archived applicability and formal JS state across six block orders',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  for(let attempt=0;attempt<6;attempt++)for(const status of ['ok','not-run','exit-failed','cleanup','invalid']){
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`)),records=ev.processRecords.map(x=>JSON.parse(Buffer.from(x.stdoutBase64,'base64').toString('utf8'))),processRecords=structuredClone(ev.processRecords);
    if(status==='not-run')processRecords[0].status='not-run';if(status==='exit-failed')processRecords[0].status='exit-failed';if(status==='cleanup')processRecords[0].treeCleanup='unverified';if(status==='invalid')processRecords[0].stdoutBase64=Buffer.from('{invalid').toString('base64');
    const js=classifyGh51FormalAttempt(plan,plan.series[0],attempt,{...ev,processRecords});assert.equal(js.readiness.status,status==='ok'?compareWrapperGroups(records).status:'not-compared');compare(records,`${attempt}/${status}`);
  }
});

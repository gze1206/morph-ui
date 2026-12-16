import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {compareWrapperGroups} from '../runtimes/threejs/gh51-wrapper-compare.js';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';
import {gh51CrossGroupWrapperItems} from '../runtimes/threejs/gh51-wrapper-logical.js';

const run=records=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-identity'],{input:JSON.stringify({records}),encoding:'utf8',timeout:10000});
function compare(records,label){let js,threw=false;try{js=compareWrapperGroups(records).checks.wrappers;}catch(error){assert.ok(error instanceof TypeError,`${label}: ${error}`);threw=true;}const actual=run(records);if(threw){assert.equal(actual.status,1,label);assert.equal(actual.stderr.trim(),'invalid-input',label);}else{assert.equal(actual.status,0,`${label}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(js)+'\n',label);}}
const fixture=()=>['pass-off','pass-on','manual-optimized'].map(group=>({group,unverified:[...gh51CrossGroupWrapperItems]}));
const attach=(r)=>{r.logical={wrappers:r.group==='manual-optimized'?null:{initial:[{id:'a',visible:true}],hidden:[{id:'a',visible:false}]}};r.featureDifferences=r.group==='manual-optimized'?[{feature:'non-drawn-wrapper-lookup',status:'unsupported'}]:[];};

test('GH-190 identity matches JS for presence masks, permutations and transitions',()=>{
  for(let mask=0;mask<8;mask++)for(const reverse of [false,true]){const records=fixture();records.forEach((r,i)=>{if(mask&(1<<i))attach(r);});if(reverse)records.reverse();compare(records,`${mask}/${reverse}`);}
  const records=fixture();assert.equal(compareWrapperGroups(records).checks.wrappers,null);compare(records,'null');for(const r of records)attach(r);assert.equal(compareWrapperGroups(records).checks.wrappers,true);compare(records,'true');records[1].logical.wrappers.hidden[0].visible=true;assert.equal(compareWrapperGroups(records).checks.wrappers,false);compare(records,'false');records[1].logical.wrappers.hidden[0].visible=false;assert.equal(compareWrapperGroups(records).checks.wrappers,true);compare(records,'restored');
});

test('GH-190 identity handles JS field and coercion variations',()=>{
  for(const field of ['logical','featureDifferences','unverified'])for(const index of [0,1,2])for(const value of [undefined,null,true,false,0,'','x',[],{},['x'],{toString:null},'\ud800']){
    const records=fixture();if(field!=='unverified')for(const r of records)attach(r);if(value===undefined)delete records[index][field];else records[index][field]=value;compare(records,`${field}/${index}/${JSON.stringify(value)}`);
  }
  for(const value of [[null],[{}],[{visible:true}],[{visible:false}],[],null,{},'x']){const records=fixture();for(const r of records)attach(r);records[0].logical.wrappers.initial=value;compare(records,`initial/${JSON.stringify(value)}`);}
  for(const invalid of [[],fixture().slice(0,2),fixture().map(x=>({...x,group:'pass-off'}))]){assert.throws(()=>compareWrapperGroups(invalid));const actual=run(invalid);assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');}
});

test('GH-190 archived identity records match JS across six orders',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  for(let attempt=0;attempt<6;attempt++)for(const state of ['ok','not-run','cleanup','invalid']){
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`)),records=ev.processRecords.map(x=>JSON.parse(Buffer.from(x.stdoutBase64,'base64').toString('utf8'))),processRecords=structuredClone(ev.processRecords);
    if(state==='not-run')processRecords[0].status='not-run';if(state==='cleanup')processRecords[0].treeCleanup='unverified';if(state==='invalid')processRecords[0].stdoutBase64=Buffer.from('{invalid').toString('base64');
    const js=classifyGh51FormalAttempt(plan,plan.series[0],attempt,{...ev,processRecords});assert.equal(js.readiness.status,state==='ok'?compareWrapperGroups(records).status:'not-compared');compare(records,`${attempt}/${state}`);
  }
});

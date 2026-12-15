import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {readFileSync} from 'node:fs';
import {inputCostCheck,inputCostSummary,requireThreeGroups} from '../runtimes/threejs/gh51-group-checks.js';
import {compareWrapperGroups} from '../runtimes/threejs/gh51-wrapper-compare.js';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

const run=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-input-cost'],{input:JSON.stringify(input),encoding:'utf8',timeout:10000});
const expected=records=>JSON.stringify({check:inputCostCheck(records),inputCosts:inputCostSummary(records)})+'\n';
const fixture=()=>['pass-off','pass-on','manual-optimized'].map((group,i)=>({group,metrics:i===2?{'prepare-ms':1}:{'read-ms':1,'parse-ms':2,'prepare-ms':3},notApplicable:i===2?{'read-ms':'manual','parse-ms':'manual'}:{},missing:{}}));

test('GH-190 wrapper input costs match JS across field types and six orders',()=>{
  const base=fixture(),cases=[[base[0],base[1],base[2]],[base[0],base[2],base[1]],[base[1],base[0],base[2]],[base[1],base[2],base[0]],[base[2],base[0],base[1]],[base[2],base[1],base[0]]];
  for(const section of ['metrics','notApplicable','missing'])for(const key of ['read-ms','parse-ms','prepare-ms'])for(const index of [0,1,2])for(const value of [undefined,null,true,false,'','x',[],{},-1,-0,0,1,1e21,1e-7]){
    const records=fixture();if(value===undefined)delete records[index][section][key];else records[index][section][key]=value;cases.push(records);
  }
  for(const records of cases){const actual=run({records});assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,expected(records));}
});

test('GH-190 archived classifications and wrapper comparisons use matching input costs',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  for(let attempt=0;attempt<6;attempt++)for(const variant of ['valid','missing','manual','different']){
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`));const records=ev.processRecords.map(x=>JSON.parse(Buffer.from(x.stdoutBase64,'base64').toString('utf8')));
    if(variant==='missing')records[0].missing={'read-ms':'lost'};if(variant==='manual')records.find(x=>x.group==='manual-optimized').notApplicable={'read-ms':'x','parse-ms':'x'};if(variant==='different')records[0].metrics['read-ms']=-1;
    const classified=classifyGh51FormalAttempt(plan,plan.series[0],attempt,{...ev,processRecords:ev.processRecords.map((x,i)=>({...x,stdoutBase64:Buffer.from(JSON.stringify(records[i])).toString('base64')}))});const compared=compareWrapperGroups(records),actual=run({records});
    assert.equal(compared.checks.inputCost,inputCostCheck(records));assert.deepEqual(compared.inputCosts,inputCostSummary(records));assert.equal(classified.readiness.status,compared.status);assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,expected(records));
  }
});

test('GH-190 archived process states control comparison and cleanup stop priority',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  for(let attempt=0;attempt<6;attempt++)for(let index=0;index<3;index++)for(const variant of ['not-run','exit-failed','cleanup','invalid-output'])for(const changed of [false,true]){
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`));
    const records=ev.processRecords.map(x=>JSON.parse(Buffer.from(x.stdoutBase64,'base64').toString('utf8'))),processRecords=structuredClone(ev.processRecords),process=processRecords[index],label=`${attempt}/${index}/${variant}/changed=${changed}`;
    process.stdoutBase64=Buffer.from('{invalid').toString('base64');
    if(variant==='not-run'){process.status='not-run';process.treeCleanup='unverified';process.errorCode='stopped';}
    if(variant==='exit-failed'){process.status='exit-failed';process.treeCleanup='unverified';}
    if(variant==='cleanup')process.treeCleanup='unverified';
    const fixedAfter=changed?{...ev.fixedAfter,source:'dirty'}:ev.fixedAfter;
    const classified=classifyGh51FormalAttempt(plan,plan.series[0],attempt,{...ev,processRecords,fixedAfter}),group=process.group;
    assert.equal(classified.blockValid,false,label);assert.equal(classified.readiness.status,'not-compared',label);assert.deepEqual(classified.readiness.unverified,[],label);
    const reason=classified.invalidReasons.find(x=>x.startsWith(`${group}: `));
    const expectedReason={ 'not-run':`${group}: not run (stopped)`, 'exit-failed':`${group}: process exit-failed, cleanup not confirmed`, cleanup:`${group}: process cleanup not confirmed`, 'invalid-output':`${group}: invalid collector output` }[variant];
    assert.equal(reason,expectedReason,label);assert.equal(classified.stop,variant==='invalid-output'?(changed?'fixed source, inputs or external files changed':null):'process cleanup not confirmed',label);
    const compared=compareWrapperGroups(records),actual=run({records});assert.equal(compared.checks.inputCost,inputCostCheck(records),label);assert.deepEqual(compared.inputCosts,inputCostSummary(records),label);assert.equal(actual.status,0,`${label}: ${actual.stderr}`);assert.equal(actual.stdout,expected(records),label);
  }
});

test('GH-190 input cost size, depth, escaped duplicate and numeric boundaries',()=>{
  const records=fixture();records[0]['\ud800']=1;records[1]['\udc00']=2;
  const raw=JSON.stringify({records}).replace('"read-ms":1','"read-ms":1,"read-\\u006ds":1e400'),parsed=JSON.parse(raw);
  const invoke=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-input-cost'],{input,encoding:'utf8',timeout:10000});
  const actual=invoke(raw);assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,expected(parsed.records));
  const limit=8*1024*1024,padded=raw+' '.repeat(limit-Buffer.byteLength(raw));const at=invoke(padded);assert.equal(at.status,0,at.stderr);assert.equal(at.stdout,expected(parsed.records));const over=invoke(padded+' ');assert.equal(over.status,1);assert.equal(over.stderr.trim(),'invalid-input');
  for(const [depth,accepted] of [[255,true],[256,false]]){let extra=null;for(let i=0;i<depth;i++)extra=[extra];const result=run({records,extra});assert.equal(result.status,accepted?0:1,result.stderr);if(!accepted)assert.equal(result.stderr.trim(),'depth-limit');}
});

test('GH-190 input cost rejects malformed group structure',()=>{
  for(const records of [[],fixture().slice(0,2),fixture().map(x=>({...x,group:'pass-off'}))]){assert.throws(()=>requireThreeGroups(records));const actual=run({records});assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');}
});

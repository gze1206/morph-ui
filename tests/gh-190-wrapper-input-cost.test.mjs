import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {readFileSync} from 'node:fs';
import {inputCostCheck,inputCostSummary} from '../runtimes/threejs/gh51-group-checks.js';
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

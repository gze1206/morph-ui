import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

const run=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-environment-state'],{input,encoding:'utf8',timeout:30000});
const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
const evidence=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
const good={source:'clean',inputs:'unchanged',external:'unchanged'};

function reference(input) {
  const candidate=structuredClone(plan);candidate.fixed=input.fixed;
  const records=structuredClone(evidence.processRecords);
  for(const record of records){record.status='error';record.treeCleanup='confirmed';}
  if(input.cleanupUnconfirmed)records[0].status='not-run';
  const judged=classifyGh51FormalAttempt(candidate,candidate.series[0],0,{processRecords:records,isolation:{method:'process-group'},isolationAfter:input.isolationAfter,fixedAfter:input.fixedAfter});
  return {invalidReasons:judged.invalidReasons.filter(x=>x.startsWith('isolation ')||x==='fixed files not rechecked'||x==='fixed source, inputs or external files changed'),stop:judged.stop};
}

test('GH-190 environment and stop reasons match the JS attempt classifier',()=>{
  const values=[undefined,null,false,true,0,-0,1,1e21,1e-7,'','changed','\ud800','\udc00',[],{},good,{...good,source:'dirty'},{...good,inputs:null},{...good,external:[]},{'\ud800':1,...good}];
  const cases=[];
  for(const fixed of [undefined,null,{},false,0,'',[],{toString:1}])for(const fixedAfter of values)cases.push({fixed,fixedAfter,isolationAfter:'unchanged',cleanupUnconfirmed:false});
  for(const isolationAfter of values)for(const cleanupUnconfirmed of [false,true])cases.push({fixed:{},fixedAfter:good,isolationAfter,cleanupUnconfirmed});
  for(const field of ['toString','valueOf','Symbol.toPrimitive'])for(const value of [1,'x',{},null])for(const nested of [false,true]) {
    const item={[field]:value};cases.push({fixed:null,fixedAfter:null,isolationAfter:nested?[[item]]:item,cleanupUnconfirmed:false});
  }
  for(const input of cases) {
    let expected,threw=false;try{expected=reference(input);}catch(error){assert.ok(error instanceof TypeError);threw=true;}
    const actual=run(JSON.stringify(input));
    assert.equal(actual.status,threw?1:0,`${JSON.stringify(input)}: ${actual.stderr}`);
    if(threw)assert.equal(actual.stderr.trim(),'invalid-input');else assert.equal(actual.stdout,JSON.stringify(expected)+'\n',JSON.stringify(input));
  }
});

test('GH-190 environment input size and cleanup flag boundaries',()=>{
  const base={fixed:{},fixedAfter:good,isolationAfter:'unchanged',cleanupUnconfirmed:false};
  for(const flag of [undefined,null,0,'false',[],{}]) {
    const input={...base,cleanupUnconfirmed:flag},actual=run(JSON.stringify(input));
    assert.equal(actual.status,1,JSON.stringify(flag));assert.equal(actual.stderr.trim(),'invalid-input');
  }
  const json=JSON.stringify(base),atLimit=json+' '.repeat(8*1024*1024-Buffer.byteLength(json));
  const accepted=run(atLimit);assert.equal(accepted.status,0,accepted.stderr);assert.equal(accepted.stdout,JSON.stringify(reference(base))+'\n');
  const rejected=run(atLimit+' ');assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
});

test('GH-190 environment preserves escaped duplicate keys and depth boundary',()=>{
  const base={fixed:{},fixedAfter:good,isolationAfter:'unchanged',cleanupUnconfirmed:false};
  for(const raw of [JSON.stringify(base).replace('"isolationAfter":"unchanged"','"isolationAfter":"changed","isolation\\u0041fter":"unchanged"'),JSON.stringify(base).replace('"isolationAfter":"unchanged"','"isolationAfter":"unchanged","isolation\\u0041fter":"changed"')]) {
    const expected=reference(JSON.parse(raw)),actual=run(raw);
    assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
  }
  for(const [count,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<count;i++)extra=[extra];
    const actual=run(JSON.stringify({...base,extra}));assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted)assert.equal(actual.stdout,JSON.stringify(reference(base))+'\n');else assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

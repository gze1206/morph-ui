import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {verdict} from '../runtimes/threejs/gh51-group-checks.js';
import {compareWrapperGroups} from '../runtimes/threejs/gh51-wrapper-compare.js';
import {gh51CrossGroupWrapperItems} from '../runtimes/threejs/gh51-wrapper-logical.js';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

const run=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-verdict'],{input:JSON.stringify(input),encoding:'utf8',timeout:10000});
function compare(input,label){const expected=verdict(input.checks,input.records,input.cleared),actual=run(input);assert.equal(actual.status,0,`${label}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n',label);}

test('GH-190 verdict matches JS across check and unverified permutations',()=>{
  for(const a of [true,false,null])for(const b of [true,false,null])for(const c of [true,false,null])for(const extra of [undefined,null,[],['b','a','b'],['\ud800','\udc00','é'],'single'])for(const clear of [[],['a'],['unspecified']]){
    const input={checks:{a,b,c},records:[{unverified:extra},{unverified:['z','a']},{}],cleared:clear};compare(input,`${a}/${b}/${c}/${JSON.stringify(extra)}/${clear}`);
  }
  for(const value of [0,-0,1e21,1e-7,'',[],{},'true'])compare({checks:{x:value},records:[{unverified:[]}],cleared:[]},`value/${JSON.stringify(value)}`);
});

test('GH-190 archived wrapper verdict matches actual JS comparison and formal classification',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  for(let attempt=0;attempt<6;attempt++)for(const variant of ['original','clear','failed','unverified']){
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`)),records=ev.processRecords.map(x=>JSON.parse(Buffer.from(x.stdoutBase64,'base64').toString('utf8')));
    if(variant==='clear')for(const r of records)r.unverified=[];if(variant==='failed')records[0].hasPixels=false;if(variant==='unverified')records[0].unverified=['z','a','a'];
    const wrapper=compareWrapperGroups(records),cleared=wrapper.checks.wrappers===true?gh51CrossGroupWrapperItems:[],actual=run({checks:wrapper.checks,records,cleared});
    const js=classifyGh51FormalAttempt(plan,plan.series[0],attempt,{...ev,processRecords:ev.processRecords.map((r,i)=>({...r,stdoutBase64:Buffer.from(JSON.stringify(records[i])).toString('base64')}))});
    assert.equal(js.readiness.status,wrapper.status);assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify({unverified:wrapper.unverified,status:wrapper.status})+'\n');
  }
});

test('GH-190 verdict explicitly rejects unsupported non-string values',()=>{
  for(const unverified of [[1],[null],[{}],true,1,{},[[]]]){const input={checks:{x:true},records:[{unverified}],cleared:[]};assert.doesNotThrow(()=>verdict(input.checks,input.records,input.cleared));const actual=run(input);assert.equal(actual.status,1,JSON.stringify(unverified));assert.equal(actual.stderr.trim(),'invalid-input');}
});

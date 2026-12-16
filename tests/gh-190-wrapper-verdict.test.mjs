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

test('GH-190 verdict accepts escaped duplicate keys and depth and byte boundaries',()=>{
  const text='{"checks":{"x":false,"\\u0078":true,"\\ud800":null},"records":[{"unverified":["\\ud800","\\udc00","é","a","a"]}],"cleared":["a"]}',input=JSON.parse(text),expected=JSON.stringify(verdict(input.checks,input.records,input.cleared))+'\n',invoke=raw=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-verdict'],{input:raw,encoding:'utf8',timeout:10000});
  const actual=invoke(text);assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,expected);
  const limit=8*1024*1024,padded=text+' '.repeat(limit-Buffer.byteLength(text)),at=invoke(padded);assert.equal(at.status,0,at.stderr);assert.equal(at.stdout,expected);const over=invoke(padded+' ');assert.equal(over.status,1);assert.equal(over.stderr.trim(),'invalid-input');
  for(const [depth,ok] of [[255,true],[256,false]]){let extra=null;for(let i=0;i<depth;i++)extra=[extra];const result=invoke(JSON.stringify({...input,extra}));assert.equal(result.status,ok?0:1,result.stderr);if(!ok)assert.equal(result.stderr.trim(),'depth-limit');}
});

test('GH-190 verdict compares large string arrays with JS under time limits',()=>{
  const values=Array.from({length:30000},(_,i)=>`item-${i}-${'x'.repeat(30)}`),input=JSON.stringify({checks:{a:true,b:null},records:[{unverified:values},{unverified:values}],cleared:values.filter((_,i)=>i%2===0)});assert.ok(Buffer.byteLength(input)<8*1024*1024);
  const startJs=performance.now(),js=spawnSync(process.execPath,['--input-type=module','-e',`import {verdict as f} from './runtimes/threejs/gh51-group-checks.js';let s='';for await(const c of process.stdin)s+=c;const x=JSON.parse(s);process.stdout.write(JSON.stringify(f(x.checks,x.records,x.cleared))+'\\n')`],{input,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024}),jsMs=performance.now()-startJs;assert.equal(js.status,0,js.stderr);assert.ok(jsMs<10000);
  const startFs=performance.now(),actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-verdict'],{input,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024}),fsMs=performance.now()-startFs;assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,js.stdout);assert.ok(fsMs<10000);console.log(`wrapper verdict bytes=${Buffer.byteLength(input)} js_ms=${Math.round(jsMs)} fsharp_ms=${Math.round(fsMs)}`);
});

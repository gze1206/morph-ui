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

test('GH-190 archived records exercise each applicability result in both directions',()=>{
  for(let attempt=0;attempt<6;attempt++)for(const key of keys){
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`)),records=ev.processRecords.map(x=>JSON.parse(Buffer.from(x.stdoutBase64,'base64').toString('utf8')));
    for(const r of records){r.notApplicable??={};if(key==='focus'){delete r.notApplicable.focus;r.unverified=[...new Set([...(r.unverified??[]),'focus'])];}if(key==='hostFocus')delete r.hostFocus;if(key==='assets'){delete r.assets;delete r.notApplicable['asset-fallback'];r.unverified=[...new Set([...(r.unverified??[]),'asset-fallback'])];}}
    assert.equal(select(compareWrapperGroups(records))[key],null,`${attempt}/${key}/null`);compare(records,`${attempt}/${key}/null`);
    for(const r of records){if(key==='focus')r.notApplicable.focus='reason';if(key==='hostFocus')r.hostFocus={canvasAttached:true,forward:'gh51-after',backward:'gh51-before'};if(key==='assets'){r.assets={references:[]};r.notApplicable['asset-fallback']='reason';}}
    assert.equal(select(compareWrapperGroups(records))[key],true,`${attempt}/${key}/true`);compare(records,`${attempt}/${key}/true`);
    if(key==='focus')records[1].notApplicable.focus=null;if(key==='hostFocus')records[1].hostFocus.backward='wrong';if(key==='assets')records[1].assets.references=[{}];
    assert.equal(select(compareWrapperGroups(records))[key],false,`${attempt}/${key}/false`);compare(records,`${attempt}/${key}/false`);
    if(key==='focus')records[1].notApplicable.focus='reason';if(key==='hostFocus')records[1].hostFocus.backward='gh51-before';if(key==='assets')records[1].assets.references=[];
    assert.equal(select(compareWrapperGroups(records))[key],true,`${attempt}/${key}/restored`);compare(records,`${attempt}/${key}/restored`);
  }
});

test('GH-190 large short-key applicability input matches timed JS',()=>{
  const ev=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json')),records=ev.processRecords.map(x=>JSON.parse(Buffer.from(x.stdoutBase64,'base64').toString('utf8')));
  for(const r of records){r.extra=Object.fromEntries(Array.from({length:30000},(_,i)=>[`k${i}`,i]));r.extraArray=Array.from({length:30000},(_,i)=>i);}
  const input=JSON.stringify({records});assert.ok(Buffer.byteLength(input)<8*1024*1024);
  const startJs=performance.now(),js=spawnSync(process.execPath,['--input-type=module','-e',`import {compareWrapperGroups as f} from './runtimes/threejs/gh51-wrapper-compare.js';let s='';for await(const c of process.stdin)s+=c;const x=f(JSON.parse(s).records).checks;process.stdout.write(JSON.stringify({focus:x.focus,hostFocus:x.hostFocus,assets:x.assets})+'\\n')`],{input,encoding:'utf8',timeout:10000}),jsMs=performance.now()-startJs;
  assert.equal(js.status,0,js.stderr);assert.ok(jsMs<10000,`JS ${jsMs} ms`);
  const startFs=performance.now(),actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-applicability'],{input,encoding:'utf8',timeout:10000}),fsMs=performance.now()-startFs;
  assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,js.stdout);assert.ok(fsMs<10000,`F# ${fsMs} ms`);console.log(`applicability bytes=${Buffer.byteLength(input)} js_ms=${Math.round(jsMs)} fsharp_ms=${Math.round(fsMs)}`);
});

test('GH-190 applicability checks true, false and null in both directions',()=>{
  for(const key of keys){const records=fixture();const initial=select(compareWrapperGroups(records))[key];assert.equal(initial,null,key);compare(records,`${key}/null`);
    for(const record of records){if(key==='focus')record.notApplicable={focus:''};if(key==='hostFocus')record.hostFocus={canvasAttached:true,forward:'gh51-after',backward:'gh51-before'};if(key==='assets'){record.assets={references:[]};record.notApplicable={'asset-fallback':''};}}
    assert.equal(select(compareWrapperGroups(records))[key],true,key);compare(records,`${key}/true`);
    if(key==='focus')records[1].notApplicable.focus=null;if(key==='hostFocus')records[1].hostFocus.backward='wrong';if(key==='assets')records[1].assets.references=[{}];
    assert.equal(select(compareWrapperGroups(records))[key],false,key);compare(records,`${key}/false`);
  }
});

test('GH-190 applicability preserves duplicate escaped keys and JSON limits',()=>{
  const records=fixture();for(const r of records){r.hostFocus={canvasAttached:true,forward:'gh51-after',backward:'gh51-before'};r['\ud800']={'\udc00':1};}
  const json=JSON.stringify({records}),raw=json.replace('"canvasAttached":true','"canvasAttached":false,"canvas\\u0041ttached":true'),parsed=JSON.parse(raw),invoke=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-applicability'],{input,encoding:'utf8',timeout:10000});
  const actual=invoke(raw);assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(select(compareWrapperGroups(parsed.records)))+'\n');
  const limit=8*1024*1024,padded=raw+' '.repeat(limit-Buffer.byteLength(raw)),at=invoke(padded);assert.equal(at.status,0,at.stderr);assert.equal(at.stdout,actual.stdout);const over=invoke(padded+' ');assert.equal(over.status,1);assert.equal(over.stderr.trim(),'invalid-input');
  for(const [depth,ok] of [[255,true],[256,false]]){let extra=null;for(let i=0;i<depth;i++)extra=[extra];const result=invoke(JSON.stringify({records,extra}));assert.equal(result.status,ok?0:1,result.stderr);if(!ok)assert.equal(result.stderr.trim(),'depth-limit');}
  for(const r of records)r.extra=Array.from({length:20000},(_,i)=>({id:i}));compare(records,'large array');
});

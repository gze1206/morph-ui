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

test('GH-190 archived identity records transition null, true, false and true',()=>{
  for(let attempt=0;attempt<6;attempt++){
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`)),records=ev.processRecords.map(x=>JSON.parse(Buffer.from(x.stdoutBase64,'base64').toString('utf8')));
    for(const r of records){r.logical??={};delete r.logical.wrappers;r.unverified=[...new Set([...(r.unverified??[]),...gh51CrossGroupWrapperItems])];}
    assert.equal(compareWrapperGroups(records).checks.wrappers,null);compare(records,`${attempt}/null`);
    for(const r of records){r.logical.wrappers=r.group==='manual-optimized'?null:{initial:[{'\ud800':1,visible:true}],hidden:[{'\udc00':2,visible:false}]};r.featureDifferences=r.group==='manual-optimized'?[{feature:'non-drawn-wrapper-lookup',status:'unsupported'}]:[];}
    assert.equal(compareWrapperGroups(records).checks.wrappers,true);compare(records,`${attempt}/true`);
    const target=records.find(r=>r.group==='pass-on');target.logical.wrappers.hidden[0].visible=true;assert.equal(compareWrapperGroups(records).checks.wrappers,false);compare(records,`${attempt}/false`);
    target.logical.wrappers.hidden[0].visible=false;assert.equal(compareWrapperGroups(records).checks.wrappers,true);compare(records,`${attempt}/restored`);
  }
});

test('GH-190 identity honors duplicate keys, input limits and large arrays',()=>{
  const records=fixture();for(const r of records)attach(r);
  const json=JSON.stringify({records}),raw=json.replace('"visible":true','"visible":false,"visi\\u0062le":true'),parsed=JSON.parse(raw),invoke=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-identity'],{input,encoding:'utf8',timeout:10000});
  const actual=invoke(raw);assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(compareWrapperGroups(parsed.records).checks.wrappers)+'\n');
  const limit=8*1024*1024,padded=raw+' '.repeat(limit-Buffer.byteLength(raw)),at=invoke(padded);assert.equal(at.status,0,at.stderr);assert.equal(at.stdout,actual.stdout);const over=invoke(padded+' ');assert.equal(over.status,1);assert.equal(over.stderr.trim(),'invalid-input');
  for(const [depth,ok] of [[255,true],[256,false]]){let extra=null;for(let i=0;i<depth;i++)extra=[extra];const result=invoke(JSON.stringify({records,extra}));assert.equal(result.status,ok?0:1,result.stderr);if(!ok)assert.equal(result.stderr.trim(),'depth-limit');}
  const many=Array.from({length:5000},(_,i)=>({id:`item${i}`,visible:true}));for(const r of records.filter(x=>x.group!=='manual-optimized'))r.logical.wrappers={initial:many,hidden:many.map(x=>({...x,visible:false}))};compare(records,'large wrappers');
});

test('GH-190 identity large nested numeric and coercion keys match timed JS',()=>{
  const records=fixture();for(const r of records)attach(r);
  const initial=Array.from({length:10000},(_,i)=>({id:i,visible:true,data:{n:-0,big:1e21,small:1e-7,toString:1,valueOf:null,nested:[{a:'x'.repeat(30)},[i,i+1]]}})),hidden=initial.map(x=>({...x,visible:false}));
  for(const r of records.filter(x=>x.group!=='manual-optimized'))r.logical.wrappers={initial,hidden};
  const json=JSON.stringify({records}),input=json.replace('"n":0','"n":-0');assert.notEqual(input,json);assert.ok(Buffer.byteLength(input)>4*1024*1024&&Buffer.byteLength(input)<8*1024*1024);
  const startJs=performance.now(),js=spawnSync(process.execPath,['--input-type=module','-e',`import {compareWrapperGroups as f} from './runtimes/threejs/gh51-wrapper-compare.js';let s='';for await(const c of process.stdin)s+=c;process.stdout.write(JSON.stringify(f(JSON.parse(s).records).checks.wrappers)+'\\n')`],{input,encoding:'utf8',timeout:10000}),jsMs=performance.now()-startJs;
  assert.equal(js.status,0,js.stderr);assert.ok(jsMs<10000,`JS ${jsMs} ms`);
  const startFs=performance.now(),actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-identity'],{input,encoding:'utf8',timeout:10000}),fsMs=performance.now()-startFs;
  assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,js.stdout);assert.ok(fsMs<10000,`F# ${fsMs} ms`);console.log(`wrapper identity bytes=${Buffer.byteLength(input)} js_ms=${Math.round(jsMs)} fsharp_ms=${Math.round(fsMs)}`);
});

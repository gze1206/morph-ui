import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';
const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
const normalizeReason=(message, groups)=>{
 const group=groups.find(g=>message.startsWith(g+': '));
 const body=group?message.slice(group.length+2):message;
 let reason;
 if(body.startsWith('process ')||body.startsWith('not run ('))reason='process';
 else if(body==='invalid collector output')reason='collector';
 else if(body==='warm-up count does not match the series')reason='warmup';
 else if(body==='collector source does not match the fixed clean commit')reason='source';
 else if(body==='collector browser does not match the fixed environment')reason='browser';
 else if(body==='replay did not pass')reason='replay';
 else if(body==='no pixels drawn')reason='pixels';
 else if(body.startsWith('no valid '))reason='metric:'+body.slice(9);
 else if(body==='frame differs between groups')return 'frame';
 else if(body.startsWith('isolation '))return 'isolation';
 else if(body==='fixed files not rechecked')return 'fixed-missing';
 else if(body==='fixed source, inputs or external files changed')return 'fixed-changed';
 else throw new Error('unknown JS reason '+message);
 return group+':'+reason;
};
const normalizeSample=(sample, groups)=>{
 let detail=[];
 if(sample.status==='missing')detail=[sample.group+':process'];
 if(sample.status==='failed')detail=sample.reason.split('; ').map(x=>normalizeReason(sample.group+': '+x,groups));
 if(sample.status==='excluded'){
  assert.equal(typeof sample.reason,'string');
  const prefix='attempt invalid: ';
  assert.ok(sample.reason.startsWith(prefix));
  detail=sample.reason.slice(prefix.length).split('; ').map(x=>normalizeReason(x,groups));
 }
 return {group:sample.group,metric:sample.metric,status:sample.status,value:sample.value,reasons:detail};
};
test('GH-164 excluded sample reason is read independently of attempt reasons',()=>{
 const sample={group:'pass-off',metric:'frame-ms',status:'excluded',value:2,reason:'attempt invalid: isolation changed'};
 const normalized=normalizeSample(sample,['pass-off']);
 assert.deepEqual(normalized.reasons,['isolation']);
 assert.notDeepEqual(normalized.reasons,['frame']);
 assert.throws(()=>normalizeSample({...sample,reason:undefined},['pass-off']));
});
const sha=s=>createHash('sha256').update(s).digest('hex');
const hash='a'.repeat(64);
const publicCollector=(record, input)=>{
 const plan=input.plan;
 const unconfirmed=record.status==='not-run'||record.treeCleanup==='unverified'||(input.isolation.method==='windows-job'?!['confirmed','not-started'].includes(record.treeCleanup):record.status==='exit-failed');
 if(record.status!=='ok'||unconfirmed)return null;
 let data;try{data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));if(!data||typeof data!=='object'||Array.isArray(data)||data.group!==record.group||data.engine!==plan.target.engine||data.workload!==plan.target.workload||data.stage!==plan.target.stage||!data.metrics||typeof data.metrics!=='object'||Array.isArray(data.metrics))return null;}catch{return null;}
 return {targetMatch:true,warmupMatch:data.warmup===input.series.warmup,sourceMatch:!plan.fixed||(data.sourceCommit===plan.fixed.source.commit&&data.sourceClean===true),browserMatch:!plan.fixed||data.browser===plan.fixed.environment.browser.value,replayPass:data.replayPass===true,hasPixels:data.hasPixels===true,frameSha256:/^[0-9a-f]{64}$/.test(data.frameSha256??'')?data.frameSha256:null,metrics:plan.metrics.map(({name})=>({name,value:typeof data.metrics[name]==='number'&&Number.isFinite(data.metrics[name])&&data.metrics[name]>=0?data.metrics[name]:null}))};
};
test('GH-164 archived JS decisions and samples match normalized evidence',{timeout:120000},()=>{
 const cases=[];const expected=[];
 for(let attempt=0;attempt<6;attempt++){
  const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`));
  const base={plan,series:plan.series[0],attempt,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  const variants=[base];
  for(const field of ['warmup','replayPass','hasPixels','frameSha256','sourceClean','browser']){const x=structuredClone(base),r=x.processRecords[0],d=JSON.parse(Buffer.from(r.stdoutBase64,'base64'));d[field]=field==='warmup'?999:field==='frameSha256'?'b'.repeat(64):field==='browser'?'other':false;r.stdoutBase64=Buffer.from(JSON.stringify(d)).toString('base64');variants.push(x);}
  for(const [status,cleanup] of [['timeout','confirmed'],['spawn-error','not-started'],['output-limit','confirmed'],['runner-error','confirmed'],['not-run','unverified'],['exit-failed','unverified']]){const x=structuredClone(base);x.processRecords[0].status=status;x.processRecords[0].treeCleanup=cleanup;variants.push(x);}
  {const x=structuredClone(base);x.fixedAfter={source:'dirty',inputs:'unchanged',external:'unchanged'};variants.push(x);}
  {const x=structuredClone(base);x.fixedAfter=null;variants.push(x);}
  {const x=structuredClone(base);x.isolationAfter='changed';variants.push(x);}
  {const x=structuredClone(base);x.processRecords[0].stdoutBase64=Buffer.from('invalid JSON').toString('base64');variants.push(x);}
  {const x=structuredClone(base),r=x.processRecords[0],d=JSON.parse(Buffer.from(r.stdoutBase64,'base64'));d.group='other';r.stdoutBase64=Buffer.from(JSON.stringify(d)).toString('base64');variants.push(x);}
  {const x=structuredClone(base),r=x.processRecords[0],d=JSON.parse(Buffer.from(r.stdoutBase64,'base64'));d.metrics[plan.metrics[0].name]=-1;r.stdoutBase64=Buffer.from(JSON.stringify(d)).toString('base64');variants.push(x);}
  {const x=structuredClone(base);x.isolation={method:'process-tree'};for(const r of x.processRecords)r.treeCleanup='collector-exited';variants.push(x);}
  {const x=structuredClone(base);x.isolation={method:'process-tree'};x.processRecords[0].status='exit-failed';x.processRecords[0].treeCleanup='collector-exited';variants.push(x);}
  {const x=structuredClone(base);x.plan=structuredClone(plan);delete x.plan.fixed;x.fixedAfter=null;variants.push(x);}
  {const x=structuredClone(base),r=x.processRecords[0],d=JSON.parse(Buffer.from(r.stdoutBase64,'base64'));d.warmup=999;d.replayPass=false;d.hasPixels=false;r.stdoutBase64=Buffer.from(JSON.stringify(d)).toString('base64');x.isolationAfter='changed';x.fixedAfter={source:'dirty',inputs:'unchanged',external:'unchanged'};variants.push(x);}
  {const x=structuredClone(base),r=x.processRecords[0],d=JSON.parse(Buffer.from(r.stdoutBase64,'base64'));d.sourceClean=false;d.browser='other';r.stdoutBase64=Buffer.from(JSON.stringify(d)).toString('base64');variants.push(x);}
  {const x=structuredClone(base),r=x.processRecords[0],d=JSON.parse(Buffer.from(r.stdoutBase64,'base64'));x.plan=structuredClone(plan);delete x.plan.fixed;x.fixedAfter=null;d.sourceClean=false;d.browser='other';r.stdoutBase64=Buffer.from(JSON.stringify(d)).toString('base64');variants.push(x);}
  {const x=structuredClone(base),r=x.processRecords[0],d=JSON.parse(Buffer.from(r.stdoutBase64,'base64'));d.metrics[plan.metrics[0].name]=-1;d.metrics[plan.metrics[1].name]=null;r.stdoutBase64=Buffer.from(JSON.stringify(d)).toString('base64');variants.push(x);}
  for(const x of variants){
   const result=classifyGh51FormalAttempt(x.plan,x.series,attempt,x);
   const common={planId:hash,runId:'formal-1',cache:'cold',attempt};
   const samples=JSON.stringify({schema:'gh164-formal-samples-v1',...common,samples:result.samples.map(({group,metric,status,value})=>({group,metric,status,value}))})+'\n';
   const stop={'process cleanup not confirmed':'cleanup-unconfirmed','fixed source, inputs or external files changed':'fixed-input-changed'}[result.stop]??null;
   const processes=x.processRecords.map(r=>({group:r.group,status:r.status,treeCleanup:r.treeCleanup,collector:publicCollector(r,x)}));
   const evidence=JSON.stringify({schema:'gh164-formal-attempt-evidence-v1',...common,endedUtc:'2026-01-01T00:00:00.000Z',samplesSha256:sha(samples),valid:result.blockValid,stop,isolationMethod:x.isolation.method,isolationAfter:x.isolationAfter,processes,fixedAfter:x.fixedAfter})+'\n';
   cases.push({attempt,groups:plan.groups,metrics:plan.metrics.map(m=>m.name),fixed:!!x.plan.fixed,samples,evidence});const reasons=result.invalidReasons.map(r=>normalizeReason(r,plan.groups));const primary=reasons.some(r=>r.endsWith(':process'))?'process':reasons.some(r=>r.includes(':'))?'collector':reasons.includes('frame')?'frame':reasons.includes('isolation')?'isolation':reasons.length?'fixed':'valid';expected.push({valid:result.blockValid,primary,reasons,samples:result.samples.map(s=>normalizeSample(s,plan.groups)),stop});
  }
 }
 const r=spawnSync('dotnet',['fsi','tests/formal-evidence-differential.fsx'],{input:JSON.stringify(cases),encoding:'utf8',timeout:120000});
 assert.equal(r.status,0,r.stderr);assert.deepEqual(JSON.parse(r.stdout),expected);
});
test('GH-164 evidence contract examples',{timeout:60000},()=>{const r=spawnSync('dotnet',['fsi','tests/formal-evidence.test.fsx'],{encoding:'utf8',timeout:60000});assert.equal(r.status,0,r.stdout+r.stderr);});

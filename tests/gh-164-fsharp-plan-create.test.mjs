import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,readFileSync,writeFileSync,existsSync,rmSync} from 'node:fs';
import {join} from 'node:path';
import {tmpdir} from 'node:os';
import {createHash} from 'node:crypto';
import {gh51WarmPilotPlanRules} from '../tools/gh51-warm-pilot.mjs';
const dll='tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';
const hash='a'.repeat(64);
const request={seriesId:'fsharp-test',warmup:60,attempts:6};
const facts={commit:'b'.repeat(40),hostHash:hash,runtime:'11.0.0',browser:{version:'141.0.7390.37',sha256:hash,playwright:'1.56.0'},platform:'win32-x64',collectorHash:hash,inputs:[{path:'tests/fixtures/phase2/wrappers.json',sha256:hash}],os:'Windows 11',cpu:'Intel CPU'};
const invoke=(data,path)=>spawnSync('dotnet',[dll,'pilot-plan-create-fixture',path],{input:JSON.stringify(data),encoding:'utf8',timeout:30000});
test('injected creation produces a validated public plan without overwriting',()=>{
 const dir=mkdtempSync(join(tmpdir(),'gh164-create-')),path=join(dir,'plan.json');
 try {
  const r=invoke({request,facts},path);assert.equal(r.status,0,r.stderr);assert.equal(r.stdout,'');
  const p=JSON.parse(readFileSync(path,'utf8'));assert.equal(p.schema,'gh164-fsharp-pilot-v1');assert.equal(p.collector.id,'measurement-collector-v1');assert.equal(p.browser.revision,'1194');assert.equal(p.browser.platform,'win32-x64');assert.equal('path' in p.browser,false);assert.equal('path' in p.collector,false);assert.deepEqual(p.rules,gh51WarmPilotPlanRules());
  const valid=spawnSync('dotnet',[dll,'pilot-plan-validate'],{input:JSON.stringify(p),encoding:'utf8'});assert.equal(valid.status,0,valid.stderr);
  const existing=invoke({request,facts},path);assert.equal(existing.status,1);assert.equal(existing.stdout,'');assert.deepEqual(JSON.parse(readFileSync(path,'utf8')),p);
 } finally {rmSync(dir,{recursive:true,force:true});}
});
test('creation rejects malformed or unsafe inputs without leaving output',()=>{
 const dir=mkdtempSync(join(tmpdir(),'gh164-create-'));try{
  for(const mutate of [x=>x.request.seriesId='fsharp-%2Ftmp',x=>x.request.warmup=59,x=>x.request.extra=true,x=>x.facts.cpu='prefix:/tmp/private',x=>x.facts.cpu='prefix%253A%252Ftmp',x=>x.facts.browser.sha256='wrong',x=>x.facts.inputs[0].path='/tmp/file',x=>x.facts.browser.playwright='1.56.1']){
   const x=structuredClone({request,facts});mutate(x);const path=join(dir,`${Math.random()}.json`),r=invoke(x,path);assert.equal(r.status,1,r.stderr);assert.equal(r.stdout,'');assert.equal(existsSync(path),false);
  }
 }finally{rmSync(dir,{recursive:true,force:true});}
});

test('generated plan is accepted by injected registration and approval checks',()=>{
 const dir=mkdtempSync(join(tmpdir(),'gh164-registration-')),path=join(dir,'plan.json'),collector=join(dir,'collector.mjs');
 try{
  const data=Buffer.from('fixture collector');writeFileSync(collector,data);const digest=x=>createHash('sha256').update(x).digest('hex');
  const f=structuredClone(facts);f.collectorHash=digest(data);const generated=invoke({request,facts:f},path);assert.equal(generated.status,0,generated.stderr);
  const planBytes=readFileSync(path),planId=digest(planBytes),commit=f.commit,planUrl=`https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/plan.json`,recordUrl='https://github.com/gze1206/morph-ui/pull/123#issuecomment-456';
  const freeze={planId,commit,planUrl,recordUrl,timestamp:'2026-12-11T00:00:00Z'},start={planId,timestamp:'2026-12-11T00:00:01Z'};
  const comment={id:456,html_url:recordUrl,issue_url:'https://api.github.com/repos/gze1206/morph-ui/issues/123',created_at:freeze.timestamp,updated_at:freeze.timestamp,author_association:'OWNER',body:`${planId}\n${planUrl}`};
  const responses={'repos/gze1206/morph-ui/issues/comments/456':comment,[`repos/gze1206/morph-ui/contents/docs/benchmarks/gh-51/plan.json?ref=${commit}`]:{type:'file',path:'docs/benchmarks/gh-51/plan.json',encoding:'base64',content:planBytes.toString('base64')}};
  const host='c'.repeat(64),browser='d'.repeat(64),platform=f.platform,approval={version:1,entries:[],fsharpSeries:[{planId,sourceCommit:commit,platforms:{[platform]:{measurementHost:host,measurementBrowser:browser}}}]};
  const fixture={planBase64:planBytes.toString('base64'),freeze,start,responses,approval,platform,hostSha256:host,browserSha256:browser,collectorPath:collector,observation:f.browser};
  const run=x=>spawnSync('dotnet',[dll,'pilot-series-fixture'],{input:JSON.stringify(x),encoding:'utf8',timeout:30000});
  const ok=run(fixture);assert.equal(ok.status,0,ok.stderr);assert.equal(ok.stdout,'true\n');
  const missing=structuredClone(fixture);missing.approval.fsharpSeries=[];const bad=run(missing);assert.equal(bad.status,1);assert.equal(bad.stdout,'');assert.equal(bad.stderr,'unapproved-implementation\n');
 }finally{rmSync(dir,{recursive:true,force:true});}
});

test('GH-164 AC-2 generator registers runtime provenance and approval binds it',()=>{
 const dir=mkdtempSync(join(tmpdir(),'gh164-v2-')),path=join(dir,'plan.json'),collector=join(dir,'collector.mjs');
 try {
  const bytes=Buffer.from('collector');writeFileSync(collector,bytes);const digest=x=>createHash('sha256').update(x).digest('hex');
  const f={...structuredClone(facts),collectorHash:digest(bytes),node:{version:'22.11.0',platform:'win32-x64',sha256:hash},jsPlaywright:{version:'1.56.1',sha256:hash}};
  const made=invoke({request,facts:f},path);assert.equal(made.status,0,made.stderr);
  const raw=readFileSync(path),p=JSON.parse(raw);assert.equal(p.schema,'gh164-fsharp-pilot-v2');assert.deepEqual(p.node,f.node);assert.deepEqual(p.jsPlaywright,f.jsPlaywright);
  const id=digest(raw),commit=f.commit,url=`https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/plan.json`,record='https://github.com/gze1206/morph-ui/pull/123#issuecomment-456';
  const freeze={planId:id,commit,planUrl:url,recordUrl:record,timestamp:'2026-12-11T00:00:00Z'},start={planId:id,timestamp:'2026-12-11T00:00:01Z'};
  const responses={'repos/gze1206/morph-ui/issues/comments/456':{id:456,html_url:record,issue_url:'https://api.github.com/repos/gze1206/morph-ui/issues/123',created_at:freeze.timestamp,updated_at:freeze.timestamp,author_association:'OWNER',body:`${id}\n${url}`},[`repos/gze1206/morph-ui/contents/docs/benchmarks/gh-51/plan.json?ref=${commit}`]:{type:'file',path:'docs/benchmarks/gh-51/plan.json',encoding:'base64',content:raw.toString('base64')}};
  const host='c'.repeat(64),browser='d'.repeat(64),entry={planId:id,sourceCommit:commit,node:f.node,jsPlaywright:f.jsPlaywright,platforms:{[f.platform]:{measurementHost:host,measurementBrowser:browser}}};
  const fixture={planBase64:raw.toString('base64'),freeze,start,responses,approval:{version:1,entries:[],fsharpSeries:[entry]},platform:f.platform,hostSha256:host,browserSha256:browser,collectorPath:collector,observation:f.browser};
  const call=x=>spawnSync('dotnet',[dll,'pilot-series-fixture'],{input:JSON.stringify(x),encoding:'utf8',timeout:30000});
  assert.equal(call(fixture).status,0);
  for(const mutate of [x=>delete x.approval.fsharpSeries[0].node,x=>x.approval.fsharpSeries[0].node.sha256='b'.repeat(64),x=>x.approval.fsharpSeries[0].jsPlaywright.version='1.56.2',x=>x.approval.fsharpSeries[0].jsPlaywright.path='C:/Users/private/index.mjs']) {const x=structuredClone(fixture);mutate(x);const r=call(x);assert.equal(r.status,1);assert.equal(r.stderr,'unapproved-implementation\n');}
 } finally {rmSync(dir,{recursive:true,force:true});}
});

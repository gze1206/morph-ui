import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,readFileSync,writeFileSync,existsSync,rmSync} from 'node:fs';
import {join} from 'node:path';
import {tmpdir} from 'node:os';
const dll='tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';
const hash='a'.repeat(64);
const request={seriesId:'fsharp-test',warmup:60,attempts:6};
const facts={commit:'b'.repeat(40),hostHash:hash,runtime:'11.0.0',browser:{version:'141.0.7390.37',sha256:hash,playwright:'1.56.0'},platform:'win32-x64',collectorHash:hash,inputs:[{path:'tests/fixtures/phase2/wrappers.json',sha256:hash}],os:'Windows 11',cpu:'Intel CPU'};
const invoke=(data,path)=>spawnSync('dotnet',[dll,'pilot-plan-create-fixture',path],{input:JSON.stringify(data),encoding:'utf8',timeout:30000});
test('injected creation produces a validated public plan without overwriting',()=>{
 const dir=mkdtempSync(join(tmpdir(),'gh164-create-')),path=join(dir,'plan.json');
 try {
  const r=invoke({request,facts},path);assert.equal(r.status,0,r.stderr);assert.equal(r.stdout,'');
  const p=JSON.parse(readFileSync(path,'utf8'));assert.equal(p.schema,'gh164-fsharp-pilot-v1');assert.equal(p.collector.id,'measurement-collector-v1');assert.equal(p.browser.revision,'1194');assert.equal(p.browser.platform,'win32-x64');assert.equal('path' in p.browser,false);assert.equal('path' in p.collector,false);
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

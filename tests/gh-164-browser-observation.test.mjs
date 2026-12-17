import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {resolve, dirname, basename} from 'node:path';
import {mkdtempSync, rmSync, writeFileSync, symlinkSync, mkdirSync, chmodSync, existsSync, readFileSync, cpSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {pathToFileURL} from 'node:url';
import {createHash} from 'node:crypto';
const dll=resolve('tools/MeasurementBrowser/bin/Debug/net11.0/MeasurementBrowser.dll');
const browser=process.env.GH164_BROWSER;
test('F# browser observation matches real JS Playwright on the same Chromium',async()=>{
 assert.ok(browser,'GH164_BROWSER must point to Chromium 1194');
 const temp=mkdtempSync(join(process.env.GH164_SAFE_TMP ?? tmpdir(),'gh164-plan-'));
 const work=join(temp,'work');
 try {
  const added=spawnSync('git',['worktree','add','--detach',work,'HEAD'],{encoding:'utf8',timeout:120000});assert.equal(added.status,0,added.stderr);
  const link=(target,name)=>{const p=join(temp,name);symlinkSync(target,p,process.platform==='win32'?'junction':'dir');return p;};
  const node=join(link(dirname(process.execPath),'node'),basename(process.execPath));
  const aliasBrowser=join(link(dirname(browser),'browser'),basename(browser));
  const playwright=join(link(resolve('public-playground/node_modules/playwright-core'),'playwright'),'index.mjs');
  const {makeGh51PilotPlan}=await import(pathToFileURL(join(work,'tools/gh51-pilot-plan.mjs')).href);
  const make=async browserPath=>JSON.parse(await makeGh51PilotPlan({node,browser:browserPath,playwright,cache:'warm',warmup:60,privacy:{home:'',user:''}}));
  const js=await make(aliasBrowser);
  const result=spawnSync('dotnet',[dll,'observe-browser',browser],{encoding:'utf8',timeout:60000});
  assert.equal(result.status,0,result.stderr);
  const actual=JSON.parse(result.stdout);
  assert.deepEqual(actual,{version:js.fixed.environment.browser.value,sha256:js.fixed.external.find(x=>x.path===aliasBrowser).sha256,playwright:'1.56.0'});
  const fakeBrowser=join(temp,'fake-browser');writeFileSync(fakeBrowser,'not Chromium');
  const fakeDir=join(temp,'fake-playwright');mkdirSync(fakeDir);
  writeFileSync(join(fakeDir,'index.mjs'),"export const chromium={launch:async()=>({version:()=> '999.0',close:async()=>{}})};\n");
  writeFileSync(join(fakeDir,'package.json'),'{"version":"1.56.1"}');
  const fake=JSON.parse(await makeGh51PilotPlan({node,browser:fakeBrowser,playwright:join(fakeDir,'index.mjs'),cache:'warm',warmup:60,privacy:{home:'',user:''}}));
  assert.equal(fake.fixed.environment.browser.value,'999.0');
  assert.notEqual(fake.fixed.external.find(x=>x.path===fakeBrowser).sha256,actual.sha256);
  const untrusted=spawnSync('dotnet',[dll,'observe-browser',fakeBrowser],{encoding:'utf8',timeout:60000});assert.equal(untrusted.status,1);assert.equal(untrusted.stdout,'');assert.equal(untrusted.stderr,'invalid-input\n');
  await assert.rejects(make(join(temp,'missing')));
  const denied=spawnSync('dotnet',[dll,'observe-browser',join(temp,'missing')],{encoding:'utf8',timeout:60000});assert.equal(denied.status,1);assert.equal(denied.stdout,'');
 } finally {
  spawnSync('git',['worktree','remove','--force',work],{encoding:'utf8',timeout:120000});
  rmSync(temp,{recursive:true,force:true});
 }
});
test('browser observation rejects invalid paths without output',()=>{
 const temp=mkdtempSync(join(tmpdir(),'gh164-browser-'));
 const bad=join(temp,'not-a-browser');writeFileSync(bad,'not an executable');
 try { for(const path of ['relative-browser',resolve('missing-browser'),temp,bad]){
  const result=spawnSync('dotnet',[dll,'observe-browser',path],{encoding:'utf8',timeout:60000});
  assert.equal(result.status,1,result.stderr);assert.equal(result.stdout,'');assert.equal(result.stderr,'invalid-input\n');
 }} finally {rmSync(temp,{recursive:true,force:true});}
});

test('browser observation rejects a linked ancestor before launching',()=>{
 const temp=mkdtempSync(join(tmpdir(),'gh164-link-'));
 try {
  const link=join(temp,'alias');symlinkSync(dirname(browser),link,process.platform==='win32'?'junction':'dir');
  const result=spawnSync('dotnet',[dll,'observe-browser',join(link,basename(browser))],{encoding:'utf8',timeout:60000});
  assert.equal(result.status,1,result.stderr);assert.equal(result.stdout,'');assert.equal(result.stderr,'invalid-input\n');
 } finally {rmSync(temp,{recursive:true,force:true});}
});

test('untrusted executable at the managed-looking path is never launched',()=>{
 const temp=mkdtempSync(join(tmpdir(),'gh164-fake-'));
 try {
  const root=process.platform==='win32'?join(temp,'ms-playwright'):join(temp,'.cache','ms-playwright');
  const fake=join(root,'chromium_headless_shell-1194',process.platform==='win32'?'chrome-win':'chrome-linux',process.platform==='win32'?'headless_shell.exe':'headless_shell');
  mkdirSync(dirname(fake),{recursive:true});const marker=join(temp,'launched');
  writeFileSync(fake,`#!/bin/sh\ntouch '${marker}'\n`);chmodSync(fake,0o755);
  const r=spawnSync('dotnet',[dll,'observe-browser',fake],{encoding:'utf8',timeout:60000,env:{...process.env,HOME:temp,LOCALAPPDATA:temp}});
  assert.equal(r.status,1,r.stderr);assert.equal(r.stdout,'');assert.equal(r.stderr,'invalid-input\n');assert.equal(existsSync(marker),false);
 } finally {rmSync(temp,{recursive:true,force:true});}
});

test('browser worker ignores Node driver injection variables',()=>{
 const temp=mkdtempSync(join(tmpdir(),'gh164-env-'));
 try {
  const marker=join(temp,'injected'), preload=join(temp,'preload.cjs');
  writeFileSync(preload,`require('fs').writeFileSync(${JSON.stringify(marker)},'unsafe')`);
  const r=spawnSync('dotnet',[dll,'observe-browser',browser],{encoding:'utf8',timeout:60000,env:{...process.env,NODE_OPTIONS:`--require=${preload}`,PLAYWRIGHT_NODEJS_PATH:join(temp,'missing-node')}});
  assert.equal(r.status,0,r.stderr);assert.equal(existsSync(marker),false);
 } finally {rmSync(temp,{recursive:true,force:true});}
});

test('whole-operation timeout terminates the worker and its child',()=>{
 const temp=mkdtempSync(join(tmpdir(),'gh164-timeout-'));
 try {
  const result=spawnSync('dotnet',['fsi','--quiet','--exec','tests/gh-164-browser-timeout.fsx'],{encoding:'utf8',timeout:20000,env:{...process.env,GH164_NODE:process.execPath,GH164_PIDFILE:join(temp,'pids')}});
  assert.equal(result.status,0,result.stderr);assert.equal(result.stdout,'ok\n');
 } finally {rmSync(temp,{recursive:true,force:true});}
});

test('worker exits before its child, which must still be terminated',()=>{
 const temp=mkdtempSync(join(tmpdir(),'gh164-orphan-'));
 try {
  for(const inheritPipes of ['0','1']) {
   const result=spawnSync('dotnet',['fsi','--quiet','--exec','tests/gh-164-browser-orphan.fsx'],{encoding:'utf8',timeout:20000,env:{...process.env,GH164_NODE:process.execPath,GH164_PIDFILE:join(temp,'pid'),GH164_INHERIT:inheritPipes}});
   assert.equal(result.status,0,result.stderr);assert.equal(result.stdout,'ok\n');
  }
 } finally {rmSync(temp,{recursive:true,force:true});}
});

test('public F# generator observes the trusted browser and writes a public plan',{timeout:180000},()=>{
 const temp=mkdtempSync(join(process.env.GH164_SAFE_TMP ?? tmpdir(),'gh164-create-browser-')),work=join(temp,'work');
 try{
  const added=spawnSync('git',['worktree','add','--detach',work,'HEAD'],{encoding:'utf8',timeout:120000});assert.equal(added.status,0,added.stderr);
  for(const name of ['MeasurementHost','MeasurementBrowser']){
   const src=resolve(`tools/${name}/bin`),dest=join(work,'tools',name,'bin');cpSync(src,dest,{recursive:true});
  }
  const host=join(work,'tools','MeasurementHost','bin','Debug','net11.0','MeasurementHost.dll'),collector=join(work,'runtimes','threejs','gh51-browser-runner.mjs');
  const provenance={nodePath:process.execPath,jsPlaywrightPath:resolve('public-playground/node_modules/playwright-core/index.mjs')};
  const request=join(temp,'request.json'),output=join(temp,'plan.json');writeFileSync(request,JSON.stringify({browserPath:browser,collectorPath:collector,...provenance,seriesId:'fsharp-test',warmup:60,attempts:6}));
  const badRequest=join(temp,'invalid-request.json'),badOutput=join(temp,'must-not-exist.json');writeFileSync(badRequest,JSON.stringify({browserPath:browser,collectorPath:collector,...provenance,seriesId:'fsharp-test',warmup:59,attempts:6}));
  const invalid=spawnSync('dotnet',[host,'pilot-plan-create',badRequest,badOutput],{cwd:work,encoding:'utf8',timeout:30000});assert.equal(invalid.status,1);assert.equal(invalid.stdout,'');assert.equal(existsSync(badOutput),false);
  const preload=join(temp,'spoof.cjs');writeFileSync(preload,"Object.defineProperty(process.versions, 'node', {value:'99.88.77'});\n");
  const r=spawnSync('dotnet',[host,'pilot-plan-create',request,output],{cwd:work,encoding:'utf8',timeout:120000,env:{...process.env,NODE_OPTIONS:`--require=${JSON.stringify(preload)}`}});assert.equal(r.status,0,r.stderr);assert.equal(r.stdout,'');
  const bytes=readFileSync(output),plan=JSON.parse(bytes);assert.equal(plan.browser.sha256,createHash('sha256').update(readFileSync(browser)).digest('hex'));assert.equal(plan.browser.revision,'1194');assert.equal(plan.collector.sha256,createHash('sha256').update(readFileSync(collector)).digest('hex'));assert.equal(bytes.includes(Buffer.from(browser)),false);assert.equal(bytes.includes(Buffer.from(collector)),false);
  assert.equal(plan.schema,'gh164-fsharp-pilot-v2');assert.equal(plan.node.version,process.versions.node);assert.equal(plan.node.sha256,createHash('sha256').update(readFileSync(provenance.nodePath)).digest('hex'));assert.equal(plan.jsPlaywright.sha256,createHash('sha256').update(readFileSync(provenance.jsPlaywrightPath)).digest('hex'));assert.equal(bytes.includes(Buffer.from(provenance.nodePath)),false);assert.equal(bytes.includes(Buffer.from(provenance.jsPlaywrightPath)),false);
  assert.equal('path' in plan.browser,false);assert.equal('path' in plan.collector,false);
  const digest=x=>createHash('sha256').update(x).digest('hex'),planId=digest(bytes),commit=plan.source.commit,planUrl=`https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/plan.json`,recordUrl='https://github.com/gze1206/morph-ui/pull/123#issuecomment-456';
  const freeze={planId,commit,planUrl,recordUrl,timestamp:'2026-12-11T00:00:00Z'},start={planId,timestamp:'2026-12-11T00:00:01Z'};
  const responses={'repos/gze1206/morph-ui/issues/comments/456':{id:456,html_url:recordUrl,issue_url:'https://api.github.com/repos/gze1206/morph-ui/issues/123',created_at:freeze.timestamp,updated_at:freeze.timestamp,author_association:'OWNER',body:`${planId}\n${planUrl}`},[`repos/gze1206/morph-ui/contents/docs/benchmarks/gh-51/plan.json?ref=${commit}`]:{type:'file',path:'docs/benchmarks/gh-51/plan.json',encoding:'base64',content:bytes.toString('base64')}};
  const browserDll=join(work,'tools','MeasurementBrowser','bin','Debug','net11.0','MeasurementBrowser.dll'),hostHash=digest(readFileSync(host)),browserHash=digest(readFileSync(browserDll)),platform=plan.browser.platform;
  const approval={version:1,entries:[],fsharpSeries:[{planId,sourceCommit:commit,node:plan.node,jsPlaywright:plan.jsPlaywright,platforms:{[platform]:{measurementHost:hostHash,measurementBrowser:browserHash}}}]};
  const fixture={planBase64:bytes.toString('base64'),freeze,start,responses,approval,platform,hostSha256:hostHash,browserSha256:browserHash,collectorPath:collector,observation:{version:plan.browser.version,sha256:plan.browser.sha256,playwright:'1.56.0'}};
  const checked=spawnSync('dotnet',[host,'pilot-series-fixture'],{cwd:work,input:JSON.stringify(fixture),encoding:'utf8',timeout:30000});assert.equal(checked.status,0,checked.stderr);assert.equal(checked.stdout,'true\n');
  fixture.approval.fsharpSeries=[];const refused=spawnSync('dotnet',[host,'pilot-series-fixture'],{cwd:work,input:JSON.stringify(fixture),encoding:'utf8',timeout:30000});assert.equal(refused.status,1);assert.equal(refused.stdout,'');assert.equal(refused.stderr,'unapproved-implementation\n');
  const again=spawnSync('dotnet',[host,'pilot-plan-create',request,output],{cwd:work,encoding:'utf8',timeout:120000});assert.equal(again.status,1);assert.equal(again.stdout,'');assert.deepEqual(readFileSync(output),bytes);
 }finally{spawnSync('git',['worktree','remove','--force',work],{encoding:'utf8',timeout:120000});rmSync(temp,{recursive:true,force:true});}
});

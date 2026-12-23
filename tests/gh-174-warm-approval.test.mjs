import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtempSync,mkdirSync,copyFileSync,writeFileSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {execFileSync,spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
const sha=x=>createHash('sha256').update(x).digest('hex');
// This approval test uses fixed contract data; differential JS tests keep their actual JS oracle.
const rules={primary:'frame-ms',guards:[{metric:'prepare-ms',statistic:'p50'},{metric:'first-draw-ms',statistic:'p95'}],validTarget:30,floorMs:0.01,gainShare:0.05,guardShare:0.1,warmupPolicy:60,warmupShare:0.05,trendShare:0.25,trendFloorMs:0.01,tailIterations:10,sideCostCapMs:16.7,maxAttemptsFloor:48,attemptMargin:1.25};
const sourceFiles=['tools/gh51-warm-pilot.mjs','tools/summarize-gh51-warm-pilot.mjs','tools/gh51-summary.mjs','tools/phase2-benchmark.mjs','tools/gh51-public.mjs'];
test('GH-174 archived plans retain their original JS commit and have no F# approval',()=>{
 const mapping=JSON.parse(readFileSync('tools/measurement-host-approvals.json','utf8'));
 assert.deepEqual(mapping.fsharpSeries,[],'no new-series implementation is pre-approved');
 for(const name of ['pilot-2026-12-12-warm.json','pilot-2026-12-12-warm60.json']){
  const bytes=readFileSync(join('docs/benchmarks/gh-51',name)),plan=JSON.parse(bytes),entries=mapping.entries.filter(entry=>entry.planId===sha(bytes));
  assert.equal(entries.length,1,name);assert.equal(entries[0].jsCommit,plan.fixed.source.commit,name);assert.deepEqual(entries[0].fsharp,{},name);
 }
});
test('GH-174 public warm CLI requires a committed per-plan approved host hash', {timeout:120000},()=>{
 const root=mkdtempSync(join(tmpdir(),'gh174-approval-')), data=mkdtempSync(join(tmpdir(),'gh174-plan-'));
 const git=(...args)=>execFileSync('git',['-c','user.name=test','-c','user.email=test@example.invalid','-c','core.autocrlf=false',...args],{cwd:root,encoding:'utf8'}).trim();
 try{
  const ruleCheck=spawnSync('dotnet',[resolve('tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll'),'warm-rules'],{input:JSON.stringify(rules),encoding:'utf8',timeout:30000});assert.equal(ruleCheck.status,0,ruleCheck.stderr);assert.equal(ruleCheck.stdout,'true\n');
  // The approval contract depends on tracked paths and Git history, not their JS contents.
  // The separate warm-source and CLI differential tests retain the real JS as their oracle.
  git('init','-q');mkdirSync(join(root,'tools'));for(const file of sourceFiles)writeFileSync(join(root,file),`fixture source: ${file}\n`);
  mkdirSync(join(root,'tools','MeasurementHost'));writeFileSync(join(root,'tools','MeasurementHost','MeasurementHost.fsproj'),'fixture project');
  git('add','-A');git('commit','-qm','source');const commit=git('rev-parse','HEAD');
  const binary=join(root,'.git','host');mkdirSync(binary);for(const file of ['MeasurementHost.dll','MeasurementHost.deps.json','MeasurementHost.runtimeconfig.json','FSharp.Core.dll'])copyFileSync(resolve('tools/MeasurementHost/bin/Debug/net11.0',file),join(binary,file));
  const dll=join(binary,'MeasurementHost.dll'), plan=join(data,'plan.json'), missing=join(data,'missing.json');
  const bytes=Buffer.from(JSON.stringify({fixed:{source:{commit}},rules}));writeFileSync(plan,bytes);
  const planId=sha(bytes), platform=`${process.platform}-${process.arch}`, approved=sha(readFileSync(dll)), mapping=join(root,'tools','measurement-host-approvals.json');
  const setMap=entries=>{writeFileSync(mapping,JSON.stringify({version:1,entries}));git('add',mapping);git('commit','-qm','mapping');};
  const run=()=>spawnSync('dotnet',[dll,'warm-pilot',plan,'run',missing],{cwd:root,encoding:'utf8',timeout:30000});
  const rejected=label=>{const result=run();assert.equal(result.status,1,label);assert.equal(result.stdout,'',label);assert.equal(result.stderr,'unapproved-implementation\n',label);};
  rejected('missing committed mapping');
  setMap([]);rejected('missing plan');
  setMap([{planId,jsCommit:commit,fsharp:{}}]);rejected('unapproved F#');
  setMap([{planId,jsCommit:commit,fsharp:{[platform]:'0'.repeat(64)}}]);rejected('wrong hash');
  setMap([{planId,jsCommit:'0'.repeat(40),fsharp:{[platform]:approved}}]);rejected('wrong JS commit');
  setMap([{planId,jsCommit:commit,fsharp:{[platform]:approved}}]);const ok=run();assert.equal(ok.status,1);assert.equal(ok.stdout,'');assert.equal(ok.stderr,'invalid-raw-file\n');
  const marker=join(root,'tools','MeasurementHost','MeasurementHost.fsproj');rmSync(marker);const noMarker=run();assert.equal(noMarker.status,1);assert.equal(noMarker.stdout,'');assert.equal(noMarker.stderr,'invalid-input\n');writeFileSync(marker,'fixture project');
  writeFileSync(join(root,'tools/gh51-warm-pilot.mjs'),'changed after the plan\n');git('add','--','tools/gh51-warm-pilot.mjs');git('commit','-qm','changed summarizer');
  setMap([]);rejected('unregistered plan and changed JS source');
  writeFileSync(join(root,'untracked.txt'),'dirty');rejected('unregistered plan and unclean worktree');rmSync(join(root,'untracked.txt'));
  setMap([{planId,jsCommit:commit,fsharp:{[platform]:approved}}]);const changed=run();assert.equal(changed.status,1);assert.equal(changed.stdout,'');assert.equal(changed.stderr,'invalid-input\n');
 }finally{rmSync(root,{recursive:true,force:true});rmSync(data,{recursive:true,force:true});}
});

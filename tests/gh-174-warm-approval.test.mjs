import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtempSync,mkdirSync,copyFileSync,writeFileSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {execFileSync,spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {gh51WarmPilotPlanRules,gh51WarmPilotSummarizerFiles} from '../tools/gh51-warm-pilot.mjs';
const sha=x=>createHash('sha256').update(x).digest('hex');
test('GH-174 public warm CLI requires a committed per-plan approved host hash', {timeout:120000},()=>{
 const root=mkdtempSync(join(tmpdir(),'gh174-approval-')), data=mkdtempSync(join(tmpdir(),'gh174-plan-'));
 const git=(...args)=>execFileSync('git',['-c','user.name=test','-c','user.email=test@example.invalid','-c','core.autocrlf=false',...args],{cwd:root,encoding:'utf8'}).trim();
 try{
  git('init','-q');mkdirSync(join(root,'tools'));for(const file of gh51WarmPilotSummarizerFiles)copyFileSync(resolve(file),join(root,file));
  git('add','-A');git('commit','-qm','source');const commit=git('rev-parse','HEAD');
  const binary=join(root,'.git','host');mkdirSync(binary);for(const file of ['MeasurementHost.dll','MeasurementHost.deps.json','MeasurementHost.runtimeconfig.json','FSharp.Core.dll'])copyFileSync(resolve('tools/MeasurementHost/bin/Debug/net11.0',file),join(binary,file));
  const dll=join(binary,'MeasurementHost.dll'), plan=join(data,'plan.json'), missing=join(data,'missing.json');
  const bytes=Buffer.from(JSON.stringify({fixed:{source:{commit}},rules:gh51WarmPilotPlanRules()}));writeFileSync(plan,bytes);
  const planId=sha(bytes), platform=`${process.platform}-${process.arch}`, approved=sha(readFileSync(dll)), mapping=join(root,'tools','measurement-host-approvals.json');
  const setMap=entries=>{writeFileSync(mapping,JSON.stringify({version:1,entries}));git('add',mapping);git('commit','-qm','mapping');};
  const run=()=>spawnSync('dotnet',[dll,'warm-pilot',plan,'run',missing],{cwd:root,encoding:'utf8',timeout:30000});
  const rejected=label=>{const result=run();assert.equal(result.status,1,label);assert.equal(result.stdout,'',label);assert.equal(result.stderr,'unapproved-implementation\n',label);};
  setMap([]);rejected('missing plan');
  setMap([{planId,jsCommit:commit,fsharp:{}}]);rejected('unapproved F#');
  setMap([{planId,jsCommit:commit,fsharp:{[platform]:'0'.repeat(64)}}]);rejected('wrong hash');
  setMap([{planId,jsCommit:'0'.repeat(40),fsharp:{[platform]:approved}}]);rejected('wrong JS commit');
  setMap([{planId,jsCommit:commit,fsharp:{[platform]:approved}}]);const ok=run();assert.equal(ok.status,1);assert.equal(ok.stdout,'');assert.equal(ok.stderr,'invalid-raw-file\n');
 }finally{rmSync(root,{recursive:true,force:true});rmSync(data,{recursive:true,force:true});}
});

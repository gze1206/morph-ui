import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtempSync,mkdirSync,copyFileSync,writeFileSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {spawnSync,execFileSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {gh51WarmPilotPlanRules,gh51WarmPilotSummarizerFiles} from '../tools/gh51-warm-pilot.mjs';

const sha=bytes=>createHash('sha256').update(bytes).digest('hex');
test('GH-174 public warm CLI matches the actual JS CLI for files, source and privacy', {timeout:120000},()=>{
  const root=mkdtempSync(join(tmpdir(),'gh174-cli-repo-')),data=mkdtempSync(join(tmpdir(),'gh174-cli-data-'));
  const git=(...args)=>execFileSync('git',['-c','user.name=test','-c','user.email=test@example.invalid','-c','core.autocrlf=false',...args],{cwd:root,encoding:'utf8'}).trim();
  try{
    git('init','-q');mkdirSync(join(root,'tools'));
    for(const file of gh51WarmPilotSummarizerFiles)copyFileSync(resolve(file),join(root,file));
    git('add','-A');git('commit','-qm','source');const commit=git('rev-parse','HEAD');
    const binary=join(root,'.git','host');mkdirSync(binary);for(const file of ['MeasurementHost.dll','MeasurementHost.deps.json','MeasurementHost.runtimeconfig.json','FSharp.Core.dll'])copyFileSync(resolve('tools/MeasurementHost/bin/Debug/net11.0',file),join(binary,file));
    const cli=join(root,'tools','summarize-gh51-warm-pilot.mjs'),dll=join(binary,'MeasurementHost.dll'),planPath=join(data,'plan-\ud800.json'),manifest=join(data,'manifest.json'),raw=join(data,'raw.jsonl'),evidencePath=join(data,'evidence.json');
    const rules=gh51WarmPilotPlanRules(),base={groups:['off','on'],warmup:60,rules,summary:{attempts:1,comparisons:[{baseline:'off',candidate:'on'}]},fixed:{source:{commit}}};
    const metric={'frame-ms':10,'prepare-ms':2,'first-draw-ms':3,'read-ms':0.1,'parse-ms':0.2};
    const output={warmup:60,warmupTrace:Array.from({length:60},()=>metric),metrics:metric};
    const prepare=(plan,mutate)=>{
      const planBytes=Buffer.from(JSON.stringify(plan)),planId=sha(planBytes),rawBytes=Buffer.from('raw\n');
      const evidence={blockIndex:0,runId:'run',freeze:{planId},start:{planId},pilot:true,processesComplete:true,isolationAfter:'unchanged',fixed:{applied:true,after:{source:'clean',inputs:'unchanged',external:'unchanged'}},registration:{authenticated:true},processRecords:plan.groups.slice(0,2).map(group=>({group,status:'ok',stdoutBase64:Buffer.from(JSON.stringify(output)).toString('base64')}))};
      mutate?.(evidence);const evidenceBytes=Buffer.from(JSON.stringify(evidence));writeFileSync(planPath,planBytes);writeFileSync(raw,rawBytes);writeFileSync(evidencePath,evidenceBytes);
      const files=[{path:raw,sha256:sha(rawBytes),processes:{path:evidencePath,sha256:sha(evidenceBytes)}}];writeFileSync(manifest,JSON.stringify(files));return files;
    };
    const compare=(label,accepted,runId='run')=>{
      const js=spawnSync(process.execPath,[cli,planPath,runId,manifest],{cwd:root,encoding:'utf8',timeout:30000}),fs=spawnSync('dotnet',[dll,'warm-pilot',planPath,runId,manifest],{cwd:root,encoding:'utf8',timeout:30000});
      if(accepted){assert.equal(js.status,0,`${label}: ${js.stderr}`);assert.equal(fs.status,0,`${label}: ${fs.stderr}`);assert.equal(fs.stdout,js.stdout,label);}
      else{assert.notEqual(js.status,0,`${label} JS`);assert.equal(fs.status,1,`${label}: ${fs.stderr}`);assert.equal(fs.stdout,'',label);}
    };
    prepare(base);compare('valid',true);
    prepare(base,e=>e.processRecords[0].status='not-run');compare('failed process',true);
    prepare(base);compare('wrong run',false,'other');
    const files=prepare(base);files[0].sha256='f'.repeat(64);writeFileSync(manifest,JSON.stringify(files));compare('raw hash',false);
    prepare({...base,rules:{...rules,validTarget:31}});compare('rules',false);
    prepare({...base,groups:['off','on','/home/private/secret']});compare('private path',false);
    prepare(base);writeFileSync(join(root,'tools','gh51-warm-pilot.mjs'),readFileSync(join(root,'tools','gh51-warm-pilot.mjs'))+'\n');compare('dirty source',false);
  }finally{rmSync(root,{recursive:true,force:true});rmSync(data,{recursive:true,force:true});}
});

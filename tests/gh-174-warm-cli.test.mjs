import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtempSync,mkdirSync,copyFileSync,writeFileSync,readFileSync,rmSync,openSync,closeSync,symlinkSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve,relative} from 'node:path';
import {spawnSync,execFileSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {gh51WarmPilotPlanRules,gh51WarmPilotSummarizerFiles} from '../tools/gh51-warm-pilot.mjs';

const sha=bytes=>createHash('sha256').update(bytes).digest('hex');
const jsMessage=result=>result.stderr.match(/(?:^|\n)(?:Error|SyntaxError|TypeError): ([^\r\n]*)/)?.[1];
test('GH-174 public warm CLI matches the actual JS CLI for files, source and privacy', {timeout:180000},t=>{
  const root=mkdtempSync(join(tmpdir(),'gh174-cli-repo-')),data=mkdtempSync(join(tmpdir(),'gh174-cli-data-'));
  const git=(...args)=>execFileSync('git',['-c','user.name=test','-c','user.email=test@example.invalid','-c','core.autocrlf=false',...args],{cwd:root,encoding:'utf8'}).trim();
  try{
    git('init','-q');mkdirSync(join(root,'tools'));
    for(const file of gh51WarmPilotSummarizerFiles)copyFileSync(resolve(file),join(root,file));
    const projectDir=join(root,'tools','MeasurementHost');mkdirSync(projectDir);
    for(const file of ['Program.fs','MeasurementHost.fsproj'])copyFileSync(resolve('tools/MeasurementHost',file),join(projectDir,file));
    writeFileSync(join(root,'.gitignore'),'/tools/MeasurementHost/bin/\n/tools/MeasurementHost/obj/\n');
    git('add','-A');git('commit','-qm','source');const commit=git('rev-parse','HEAD');
    const binary=join(root,'.git','host');mkdirSync(binary);for(const file of ['MeasurementHost.dll','MeasurementHost.deps.json','MeasurementHost.runtimeconfig.json','FSharp.Core.dll'])copyFileSync(resolve('tools/MeasurementHost/bin/Debug/net11.0',file),join(binary,file));
    const projectBinary=join(projectDir,'bin','Debug','net11.0');mkdirSync(projectBinary,{recursive:true});for(const file of ['MeasurementHost.dll','MeasurementHost.deps.json','MeasurementHost.runtimeconfig.json','FSharp.Core.dll'])copyFileSync(resolve('tools/MeasurementHost/bin/Debug/net11.0',file),join(projectBinary,file));
    const apphost=process.platform==='win32'?'MeasurementHost.exe':'MeasurementHost';copyFileSync(resolve('tools/MeasurementHost/bin/Debug/net11.0',apphost),join(projectBinary,apphost));
    const cli=join(root,'tools','summarize-gh51-warm-pilot.mjs'),dll=join(binary,'MeasurementHost.dll'),planPath=join(data,'plan-\ud800.json'),manifest=join(data,'manifest.json'),raw=join(data,'raw.jsonl'),evidencePath=join(data,'evidence.json');
    const rules=gh51WarmPilotPlanRules(),base={groups:['off','on'],warmup:60,rules,summary:{attempts:1,comparisons:[{baseline:'off',candidate:'on'}]},fixed:{source:{commit}}};
    const approvals=new Map(),approvalPath=join(root,'tools','measurement-host-approvals.json');
    const approve=bytes=>{
      const planId=sha(bytes);if(approvals.has(planId))return;
      approvals.set(planId,{planId,jsCommit:commit,fsharp:{[`${process.platform}-${process.arch}`]:sha(readFileSync(dll))}});
      writeFileSync(approvalPath,JSON.stringify({version:1,entries:[...approvals.values()]}));git('add','--','tools/measurement-host-approvals.json');git('commit','-qm','test approval');
    };
    const metric={'frame-ms':10,'prepare-ms':2,'first-draw-ms':3,'read-ms':0.1,'parse-ms':0.2};
    const output={warmup:60,warmupTrace:Array.from({length:60},()=>metric),metrics:metric};
    const prepare=(plan,mutate,planText=JSON.stringify(plan))=>{
      const planBytes=Buffer.from(planText),planId=sha(planBytes),rawBytes=Buffer.from('raw\n');approve(planBytes);
      const evidence={blockIndex:0,runId:'run',freeze:{planId},start:{planId},pilot:true,processesComplete:true,isolationAfter:'unchanged',fixed:{applied:true,after:{source:'clean',inputs:'unchanged',external:'unchanged'}},registration:{authenticated:true},processRecords:plan.groups.slice(0,2).map(group=>({group,status:'ok',stdoutBase64:Buffer.from(JSON.stringify(output)).toString('base64')}))};
      mutate?.(evidence);const evidenceBytes=Buffer.from(JSON.stringify(evidence));writeFileSync(planPath,planBytes);writeFileSync(raw,rawBytes);writeFileSync(evidencePath,evidenceBytes);
      const files=[{path:raw,sha256:sha(rawBytes),processes:{path:evidencePath,sha256:sha(evidenceBytes)}}];writeFileSync(manifest,JSON.stringify(files));return files;
    };
    const errors={
      'wrong run':[/^Process evidence does not name this plan and run/, 'invalid-input\n'],
      'raw hash':[/^Block file hash mismatch/, 'invalid-input\n'],
      'rules':[/^Plan rules are not the registered rules/, 'invalid-input\n'],
      'private path':[/^Summary names a private path/, 'invalid-input\n'],
      'configured home':[/^Summary names a private path/, 'invalid-input\n'],
      'dirty source':[/^Source worktree is not clean/, 'invalid-input\n'],
      'duplicate before missing':[/^Duplicate block file/, 'invalid-input\n'],
      'missing file':[/^ENOENT:/, 'invalid-raw-file\n'],
      'missing file without evidence metadata':[/^ENOENT:/, 'invalid-raw-file\n'],
      'duplicate without evidence metadata':[/^Duplicate block file/, 'invalid-input\n'],
      'groups after missing raw':[/^ENOENT:/, 'invalid-raw-file\n'],
      'invalid evidence metadata before missing evidence':[/^Missing process evidence/, 'invalid-input\n'],
      'coerced evidence hash before missing evidence':[/^ENOENT:/, 'invalid-raw-file\n'],
      'coerced evidence hash with existing evidence':[/^Process evidence hash mismatch/, 'invalid-input\n'],
      'evidence hash coercion error before missing evidence':[/^Cannot convert object to primitive value/, 'invalid-input\n'],
      'rules before duplicate':[/^Plan rules are not the registered rules/, 'invalid-input\n'],
      'hash before missing evidence':[/^Block file hash mismatch/, 'invalid-input\n'],
      'bad plan JSON':[/^(Expected|Unexpected)/, 'invalid-json\n'],
      'bad manifest JSON':[/^(Expected|Unexpected)/, 'invalid-json\n'],
      'bad evidence JSON':[/^Invalid process evidence JSON/, 'invalid-json\n'],
      'missing plan':[/^ENOENT:/, 'invalid-raw-file\n'],
      'source before duplicate':[/^Source worktree is not clean/, 'invalid-input\n']
    };
    const compare=(label,accepted,runId='run',relativePaths=false,env=process.env)=>{
      const p=relativePaths?relative(root,planPath):planPath,m=relativePaths?relative(root,manifest):manifest;
      const js=spawnSync(process.execPath,[cli,p,runId,m],{cwd:root,env,encoding:'utf8',timeout:30000}),fs=spawnSync('dotnet',[dll,'warm-pilot',p,runId,m],{cwd:root,env,encoding:'utf8',timeout:30000});
      if(accepted){assert.equal(js.status,0,`${label}: ${js.stderr}`);assert.equal(fs.status,0,`${label}: ${fs.stderr}`);assert.equal(fs.stdout,js.stdout,label);}
      else{assert.notEqual(js.status,0,`${label} JS`);assert.equal(js.stdout,'',label);assert.match(jsMessage(js),errors[label][0],`${label} JS error`);assert.equal(fs.status,1,`${label}: ${fs.stderr}`);assert.equal(fs.stderr,errors[label][1],`${label} host error`);assert.equal(fs.stdout,'',label);assert.doesNotMatch(fs.stderr,/private\/secret|fake-home\/secret/);}
    };
    prepare(base);compare('valid',true);compare('relative input paths',true,'run',true);
    // GH-164 AC-11: a nested legacy CLI must not choose a different source checkout.
    const decoy=join(binary,'tools');mkdirSync(decoy);writeFileSync(join(decoy,'summarize-gh51-warm-pilot.mjs'),'decoy');
    compare('nested legacy CLI',true);rmSync(decoy,{recursive:true});
    const userCommand='dotnet run --no-build --project tools/MeasurementHost/MeasurementHost.fsproj -- warm-pilot';
    for(const doc of ['docs/benchmarks/gh-51/README.md','docs/benchmarks/gh-51/warm-pilot-candidates.md'])assert.ok(readFileSync(resolve(doc),'utf8').includes(userCommand),`${doc} uses the F# consumer command`);
    const reference=spawnSync(process.execPath,[cli,planPath,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000});
    const userRun=spawnSync('dotnet',['run','--no-build','--project',join(projectDir,'MeasurementHost.fsproj'),'--','warm-pilot',planPath,'run',manifest],{cwd:root,encoding:'utf8',timeout:90000});
    assert.equal(reference.status,0,reference.stderr);assert.equal(userRun.status,0,userRun.stderr);assert.equal(userRun.stdout,reference.stdout);
    const jsOut=join(data,'js-output.json'),hostOut=join(data,'host-output.json');
    for(const [command,args,path] of [[process.execPath,[cli,planPath,'run',manifest],jsOut],['dotnet',[dll,'warm-pilot',planPath,'run',manifest],hostOut]]){
      const fd=openSync(path,'wx');let result;try{result=spawnSync(command,args,{cwd:root,stdio:['ignore',fd,'pipe'],encoding:'utf8',timeout:30000});}finally{closeSync(fd);}assert.equal(result.status,0,result.stderr);
    }
    assert.deepEqual(readFileSync(hostOut),readFileSync(jsOut));
    const link=join(data,'plan-link.json');let linked=true;try{symlinkSync(planPath,link,'file');}catch(error){if(['EPERM','EACCES','ENOTSUP'].includes(error.code)){linked=false;t.diagnostic(`symlink unavailable: ${error.code}`);}else throw error;}
    if(linked){const js=spawnSync(process.execPath,[cli,link,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000}),fs=spawnSync('dotnet',[dll,'warm-pilot',link,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000});assert.equal(js.status,0,js.stderr);assert.equal(fs.status,1);assert.equal(fs.stderr.trim(),'invalid-raw-file');assert.equal(fs.stdout,'');}
    const usageJs=spawnSync(process.execPath,[cli],{cwd:root,encoding:'utf8',timeout:30000}),usageHost=spawnSync('dotnet',[dll,'warm-pilot'],{cwd:root,encoding:'utf8',timeout:30000});
    assert.equal(usageJs.status,1);assert.match(jsMessage(usageJs),/^Usage: node tools\/summarize-gh51-warm-pilot\.mjs/);assert.equal(usageJs.stdout,'');assert.equal(usageHost.status,1);assert.equal(usageHost.stdout,'');assert.equal(usageHost.stderr,'invalid-operation\n');
    prepare(base,undefined,JSON.stringify(base).replace('"warmup":60','"warmup":1,"warm\\u0075p":60'));compare('escaped duplicate plan key',true);
    prepare(base,e=>e.processRecords[0].status='not-run');compare('failed process',true);
    prepare(base,e=>e.processRecords.reverse());compare('reversed process order',true);
    prepare(base,e=>e.processRecords[0].stdoutBase64='invalid');compare('invalid collector output',true);
    prepare(base);compare('wrong run',false,'other');
    const files=prepare(base);files[0].sha256='f'.repeat(64);writeFileSync(manifest,JSON.stringify(files));compare('raw hash',false);
    const missing={path:join(data,'missing'),sha256:'a'.repeat(64),processes:{path:join(data,'missing2'),sha256:'b'.repeat(64)}};
    prepare(base);writeFileSync(manifest,JSON.stringify([missing,missing]));compare('duplicate before missing',false);
    writeFileSync(manifest,JSON.stringify([missing]));compare('missing file',false);
    const noEvidence={path:missing.path,sha256:missing.sha256};writeFileSync(manifest,JSON.stringify([noEvidence]));compare('missing file without evidence metadata',false);
    writeFileSync(manifest,JSON.stringify([noEvidence,noEvidence]));compare('duplicate without evidence metadata',false);
    const noGroups=JSON.stringify({...base,groups:null});approve(Buffer.from(noGroups));writeFileSync(planPath,noGroups);writeFileSync(manifest,JSON.stringify([missing]));compare('groups after missing raw',false);
    const badEvidence=prepare(base);badEvidence[0].processes={path:join(data,'missing2'),sha256:'bad'};writeFileSync(manifest,JSON.stringify(badEvidence));compare('invalid evidence metadata before missing evidence',false);
    const coerced=prepare(base);coerced[0].processes={path:join(data,'missing2'),sha256:[coerced[0].processes.sha256]};writeFileSync(manifest,JSON.stringify(coerced));compare('coerced evidence hash before missing evidence',false);
    const coercedExisting=prepare(base);coercedExisting[0].processes.sha256=[coercedExisting[0].processes.sha256];writeFileSync(manifest,JSON.stringify(coercedExisting));compare('coerced evidence hash with existing evidence',false);
    const coercionError=prepare(base);coercionError[0].processes={path:join(data,'missing2'),sha256:{toString:null}};writeFileSync(manifest,JSON.stringify(coercionError));compare('evidence hash coercion error before missing evidence',false);
    if(process.platform==='win32'){
      const pairs=[['İ','i\u0307',true],['ΟΣ','ος',true],['ẞ','ß',true],['K','k',true],['ß','ss',false],['ΟΣ','οσ',false]];
      for(const [left,right,duplicate] of pairs){
        prepare(base);const entries=[left,right].map((name,index)=>({path:join(data,name),sha256:(index?'c':'a').repeat(64),processes:{path:join(data,`ev${index}`),sha256:'b'.repeat(64)}}));writeFileSync(manifest,JSON.stringify(entries));
        const js=spawnSync(process.execPath,[cli,planPath,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000}),fs=spawnSync('dotnet',[dll,'warm-pilot',planPath,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000});
        assert.equal(js.status,1,`${left}/${right}`);assert.match(jsMessage(js),duplicate?/^Duplicate block file/:/^ENOENT:/);assert.equal(fs.status,1);assert.equal(fs.stderr,'invalid-input\n');assert.equal(fs.stdout,'');
      }
      const unicodeRaw=join(data,'raw-ß.jsonl'),validFiles=prepare(base);copyFileSync(raw,unicodeRaw);validFiles[0].path=unicodeRaw;writeFileSync(manifest,JSON.stringify(validFiles));
      const js=spawnSync(process.execPath,[cli,planPath,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000}),fs=spawnSync('dotnet',[dll,'warm-pilot',planPath,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000});
      assert.equal(js.status,0,js.stderr);assert.equal(fs.status,1);assert.equal(fs.stderr,'invalid-input\n');assert.equal(fs.stdout,'');
      const unicodeEvidence=join(data,'evidence-ß.json'),validEvidence=prepare(base);copyFileSync(evidencePath,unicodeEvidence);validEvidence[0].processes.path=unicodeEvidence;writeFileSync(manifest,JSON.stringify(validEvidence));
      const jse=spawnSync(process.execPath,[cli,planPath,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000}),fse=spawnSync('dotnet',[dll,'warm-pilot',planPath,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000});
      assert.equal(jse.status,0,jse.stderr);assert.equal(fse.status,1);assert.equal(fse.stderr,'invalid-input\n');assert.equal(fse.stdout,'');
      const uncasedRaw=join(data,'raw-한글.jsonl'),uncasedFiles=prepare(base);copyFileSync(raw,uncasedRaw);uncasedFiles[0].path=uncasedRaw;writeFileSync(manifest,JSON.stringify(uncasedFiles));compare('uncased Unicode path',true);
      for(const target of ['raw','evidence']){
        const files=prepare(base),pairPath=join(data,`${target}-😀.jsonl`);
        if(target==='raw'){copyFileSync(raw,pairPath);files[0].path=pairPath;}else{copyFileSync(evidencePath,pairPath);files[0].processes.path=pairPath;}
        writeFileSync(manifest,JSON.stringify(files));
        const jsPair=spawnSync(process.execPath,[cli,planPath,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000}),hostPair=spawnSync('dotnet',[dll,'warm-pilot',planPath,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000});
        assert.equal(jsPair.status,0,`${target}: ${jsPair.stderr}`);assert.equal(hostPair.status,1,target);assert.equal(hostPair.stderr,'invalid-input\n',target);assert.equal(hostPair.stdout,'',target);
      }
      const unicodeCwd=join(data,'cwd-İ');mkdirSync(unicodeCwd);prepare(base);writeFileSync(manifest,JSON.stringify([{...missing,path:'missing-relative'}]));
      const jsc=spawnSync(process.execPath,[cli,planPath,'run',manifest],{cwd:unicodeCwd,encoding:'utf8',timeout:30000}),fsc=spawnSync('dotnet',[dll,'warm-pilot',planPath,'run',manifest],{cwd:unicodeCwd,encoding:'utf8',timeout:30000});
      assert.equal(jsc.status,1);assert.match(jsMessage(jsc),/^ENOENT:/);assert.equal(fsc.status,1);assert.equal(fsc.stderr,'invalid-input\n');
    }else t.diagnostic('Windows Unicode path-key cases require Windows');
    prepare({...base,rules:{...rules,validTarget:31}});writeFileSync(manifest,JSON.stringify([missing,missing]));compare('rules before duplicate',false);
    const hashFirst=prepare(base);hashFirst[0].sha256='f'.repeat(64);hashFirst[0].processes.path=join(data,'missing2');writeFileSync(manifest,JSON.stringify(hashFirst));compare('hash before missing evidence',false);
    prepare(base);writeFileSync(planPath,'{');compare('bad plan JSON',false);
    prepare(base);writeFileSync(manifest,'{');compare('bad manifest JSON',false);
    const badJson=prepare(base);writeFileSync(evidencePath,'{');badJson[0].processes.sha256=sha(Buffer.from('{'));writeFileSync(manifest,JSON.stringify(badJson));compare('bad evidence JSON',false);
    prepare(base);rmSync(planPath);compare('missing plan',false);
    prepare({...base,rules:{...rules,validTarget:31}});compare('rules',false);
    prepare({...base,groups:['off','on','/home/private/secret']});compare('private path',false);
    const privateHome='Z:/fake-home',privacyEnv={...process.env,HOME:privateHome,USERPROFILE:privateHome};
    prepare({...base,groups:['off','on',`${privateHome}/secret`]});compare('configured home',false,'run',false,privacyEnv);
    prepare({...base,groups:['off','on','public-İ']});
    const jsUnicode=spawnSync(process.execPath,[cli,planPath,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000}),hostUnicode=spawnSync('dotnet',[dll,'warm-pilot',planPath,'run',manifest],{cwd:root,encoding:'utf8',timeout:30000});
    assert.equal(jsUnicode.status,0,jsUnicode.stderr);assert.equal(hostUnicode.status,1);assert.equal(hostUnicode.stderr.trim(),'invalid-input');assert.equal(hostUnicode.stdout,'');
    prepare(base);writeFileSync(join(root,'tools','gh51-warm-pilot.mjs'),readFileSync(join(root,'tools','gh51-warm-pilot.mjs'))+'\n');compare('dirty source',false);
    writeFileSync(manifest,JSON.stringify([missing,missing]));compare('source before duplicate',false);
  }finally{rmSync(root,{recursive:true,force:true});rmSync(data,{recursive:true,force:true});}
});

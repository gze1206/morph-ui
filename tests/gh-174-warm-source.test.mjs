import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtempSync, mkdirSync, writeFileSync, rmSync, linkSync, copyFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {spawnSync, execFileSync} from 'node:child_process';
import {verifyGh51WarmPilotSummarizer, gh51WarmPilotSummarizerFiles} from '../tools/gh51-warm-pilot.mjs';

test('GH-174 warm source verifies real Git history and worktree against JS', () => {
  const root = mkdtempSync(join(tmpdir(), 'gh174-source-'));
  const git = (...args) => execFileSync('git', ['-c','user.name=test','-c','user.email=test@example.invalid',...args], {cwd:root,encoding:'utf8'}).trim();
  const compare = (commit, label) => {
    let expected, failed = false;
    try { expected = verifyGh51WarmPilotSummarizer(root, commit); } catch { failed = true; }
    const host = spawnSync('dotnet', ['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll', 'warm-source', root], {input:JSON.stringify({planCommit:commit}),encoding:'utf8',timeout:10000});
    if (failed) { assert.equal(host.status,1,label); assert.equal(host.stderr.trim(),'invalid-input',label); }
    else { assert.equal(host.status,0,`${label}: ${host.stderr}`); assert.equal(host.stdout,JSON.stringify(expected)+'\n',label); }
  };
  try {
    git('init','-q'); mkdirSync(join(root,'tools'));
    for (const file of gh51WarmPilotSummarizerFiles) writeFileSync(join(root,file),file+'\n');
    writeFileSync(join(root,'README.md'),'a\n'); git('add','-A'); git('commit','-qm','source');
    const commit=git('rev-parse','HEAD'); compare(commit,'clean');
    for (const invalid of [null, false, 3, {}, [], '', 'A'.repeat(40), 'f'.repeat(40)]) compare(invalid,`commit ${JSON.stringify(invalid)}`);
    writeFileSync(join(root,'README.md'),'b\n'); compare(commit,'dirty tracked'); git('commit','-qam','plan'); compare(commit,'later unrelated commit');
    writeFileSync(join(root,'new.txt'),'untracked'); compare(commit,'untracked'); rmSync(join(root,'new.txt'));
    git('update-index','--assume-unchanged','README.md'); compare(commit,'assume unchanged'); git('update-index','--no-assume-unchanged','README.md');
    git('update-index','--skip-worktree','README.md'); compare(commit,'skip worktree'); git('update-index','--no-skip-worktree','README.md');
    writeFileSync(join(root,'tools/gh51-warm-pilot.mjs'),'changed\n'); compare(commit,'dirty code'); git('commit','-qam','changed code'); compare(commit,'changed code committed');
  } finally { rmSync(root,{recursive:true,force:true}); }
});

test('GH-174 Git output limit agrees with JS on both sides of 1 MiB', {timeout:180000}, () => {
  const root=mkdtempSync(join(tmpdir(),'gh174-limit-'));
  const git=(...args)=>execFileSync('git',['-c','user.name=test','-c','user.email=test@example.invalid','-c','core.autocrlf=false',...args],{cwd:root,encoding:'utf8',maxBuffer:4*1024*1024}).trim();
  const compare=(commit,label)=>{
    let expected,failed=false; try { expected=verifyGh51WarmPilotSummarizer(root,commit); } catch { failed=true; }
    const host=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-source',root],{input:JSON.stringify({planCommit:commit}),encoding:'utf8',timeout:30000});
    if(failed){assert.equal(host.status,1,label);assert.equal(host.stderr.trim(),'invalid-input',label);}
    else {assert.equal(host.status,0,`${label}: ${host.stderr}`);assert.equal(host.stdout,JSON.stringify(expected)+'\n',label);}
    return failed;
  };
  try {
    git('init','-q');
    for(let i=0;i<6853;i++)writeFileSync(join(root,String(i).padStart(5,'0')+'x'.repeat(145)),'x');
    git('add','-A');git('commit','-qm','below');let commit=git('rev-parse','HEAD');
    let bytes=Buffer.byteLength(execFileSync('git',['ls-files','-v','-z'],{cwd:root,maxBuffer:4*1024*1024}));
    assert.ok(bytes < 1048576 && bytes > 1048576-153,`below: ${bytes}`);assert.equal(compare(commit,'below'),false);
    writeFileSync(join(root,'06853'+'x'.repeat(145)),'x');
    git('add','-A');git('commit','-qm','above');commit=git('rev-parse','HEAD');
    bytes=Buffer.byteLength(execFileSync('git',['ls-files','-v','-z'],{cwd:root,maxBuffer:4*1024*1024}));
    assert.ok(bytes > 1048576 && bytes < 1048576+153,`above: ${bytes}`);assert.equal(compare(commit,'above'),true);
  } finally {rmSync(root,{recursive:true,force:true});}
});

test('GH-174 rejects HEAD changed between the two rev-parse calls like JS', {timeout:60000}, () => {
  const root=mkdtempSync(join(tmpdir(),'gh174-race-')), shim=mkdtempSync(join(tmpdir(),'gh174-git-'));
  const realGit=execFileSync(process.platform==='win32'?'where.exe':'which',['git'],{encoding:'utf8'}).split(/\r?\n/)[0];
  const git=(...args)=>execFileSync(realGit,['-c','user.name=test','-c','user.email=test@example.invalid',...args],{cwd:root,encoding:'utf8'}).trim();
  const previous={PATH:process.env.PATH,NODE_OPTIONS:process.env.NODE_OPTIONS,WARM_SHIM_REAL:process.env.WARM_SHIM_REAL,WARM_SHIM_MARK:process.env.WARM_SHIM_MARK,WARM_SHIM_HEAD:process.env.WARM_SHIM_HEAD};
  try {
    git('init','-q');writeFileSync(join(root,'file'),'a');git('add','-A');git('commit','-qm','first');const first=git('rev-parse','HEAD');
    git('commit','--allow-empty','-qm','second');const second=git('rev-parse','HEAD');git('reset','--hard',first);
    const fake=join(shim,process.platform==='win32'?'git.exe':'git');try{linkSync(process.execPath,fake);}catch{copyFileSync(process.execPath,fake);}
    const script=join(shim,'preload.cjs');writeFileSync(script,`const fs=require('node:fs'),cp=require('node:child_process');const args=process.argv.slice(1);args[0]=require('node:path').basename(args[0]);const run=cp.spawnSync(process.env.WARM_SHIM_REAL,args,{encoding:'buffer'});process.stdout.write(run.stdout);process.stderr.write(run.stderr);if(args[0]==='rev-parse'&&!fs.existsSync(process.env.WARM_SHIM_MARK)){fs.writeFileSync(process.env.WARM_SHIM_MARK,'1');cp.spawnSync(process.env.WARM_SHIM_REAL,['update-ref','HEAD',process.env.WARM_SHIM_HEAD]);}process.exit(run.status??1);`);
    process.env.PATH=shim+(process.platform==='win32'?';':':')+previous.PATH;
    process.env.NODE_OPTIONS=`--require=${JSON.stringify(script)}`;process.env.WARM_SHIM_REAL=realGit;process.env.WARM_SHIM_MARK=join(shim,'seen');process.env.WARM_SHIM_HEAD=second;
    assert.throws(()=>verifyGh51WarmPilotSummarizer(root,first),error=>{assert.match(error.message,/Source commit does not match HEAD/);return true;});
    rmSync(process.env.WARM_SHIM_MARK);git('reset','--hard',first);
    const host=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-source',root],{input:JSON.stringify({planCommit:first}),encoding:'utf8',timeout:20000});
    assert.equal(host.status,1,host.stderr);assert.equal(host.stderr.trim(),'invalid-input');
  } finally {for(const [key,value] of Object.entries(previous)){if(value===undefined)delete process.env[key];else process.env[key]=value;}rmSync(root,{recursive:true,force:true});rmSync(shim,{recursive:true,force:true});}
});

test('GH-174 stops a Git process that exceeds either stream limit and keeps running', {timeout:30000}, () => {
  const shim=mkdtempSync(join(tmpdir(),'gh174-flood-'));
  const previous={PATH:process.env.PATH,NODE_OPTIONS:process.env.NODE_OPTIONS,WARM_SHIM_STREAM:process.env.WARM_SHIM_STREAM};
  try {
    const fake=join(shim,process.platform==='win32'?'git.exe':'git');try{linkSync(process.execPath,fake);}catch{copyFileSync(process.execPath,fake);}
    const script=join(shim,'preload.cjs');writeFileSync(script,"process[process.env.WARM_SHIM_STREAM].write(Buffer.alloc(1048577,120));setInterval(()=>{},1000);");
    process.env.PATH=shim+(process.platform==='win32'?';':':')+previous.PATH;process.env.NODE_OPTIONS=`--require=${JSON.stringify(script)}`;
    for(const stream of ['stdout','stderr']){
      process.env.WARM_SHIM_STREAM=stream;
      assert.throws(()=>verifyGh51WarmPilotSummarizer(shim,'a'.repeat(40)));
      const host=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-source',shim],{input:JSON.stringify({planCommit:'a'.repeat(40)}),encoding:'utf8',timeout:10000});
      assert.equal(host.error,undefined,stream);assert.equal(host.status,1,stream);assert.equal(host.stderr.trim(),'invalid-input',stream);
    }
  } finally {for(const [key,value] of Object.entries(previous)){if(value===undefined)delete process.env[key];else process.env[key]=value;}rmSync(shim,{recursive:true,force:true});}
});

test('GH-174 counts simultaneous Git stdout and stderr together at the 1 MiB boundary', {timeout:60000}, () => {
  const root=mkdtempSync(join(tmpdir(),'gh174-combined-')),shim=mkdtempSync(join(tmpdir(),'gh174-git-'));
  const realGit=execFileSync(process.platform==='win32'?'where.exe':'which',['git'],{encoding:'utf8'}).split(/\r?\n/)[0];
  const git=(...args)=>execFileSync(realGit,['-c','user.name=test','-c','user.email=test@example.invalid',...args],{cwd:root,encoding:'utf8'}).trim();
  const previous={PATH:process.env.PATH,NODE_OPTIONS:process.env.NODE_OPTIONS,WARM_SHIM_REAL:process.env.WARM_SHIM_REAL,WARM_SHIM_OUT:process.env.WARM_SHIM_OUT,WARM_SHIM_ERR:process.env.WARM_SHIM_ERR,WARM_SHIM_ENTRY:process.env.WARM_SHIM_ENTRY};
  try {
    git('init','-q');for(const name of ['file','rev-parse','ls-files','status','cat-file','diff'])writeFileSync(join(root,name),'');git('add','-A');git('commit','-qm','source');const commit=git('rev-parse','HEAD');
    const fake=join(shim,process.platform==='win32'?'git.exe':'git');try{linkSync(process.execPath,fake);}catch{copyFileSync(process.execPath,fake);}
    const script=join(shim,'preload.cjs');writeFileSync(script,`const cp=require('node:child_process');const args=process.argv.slice(1);args[0]=require('node:path').basename(args[0]);process.argv[1]=process.env.WARM_SHIM_ENTRY;const run=cp.spawnSync(process.env.WARM_SHIM_REAL,args,{encoding:'buffer'});let out=run.stdout,err=run.stderr;if(args[0]==='rev-parse'){out=Buffer.alloc(Number(process.env.WARM_SHIM_OUT),32);run.stdout.copy(out);err=Buffer.alloc(Number(process.env.WARM_SHIM_ERR),120);}let done=0;const finish=()=>{if(++done===2)process.exit(run.status??1);};process.stdout.write(out,finish);process.stderr.write(err,finish);`);
    process.env.WARM_SHIM_ENTRY=join(shim,'empty.cjs');writeFileSync(process.env.WARM_SHIM_ENTRY,'');
    process.env.PATH=shim+(process.platform==='win32'?';':':')+previous.PATH;process.env.NODE_OPTIONS=`--require=${JSON.stringify(script)}`;process.env.WARM_SHIM_REAL=realGit;
    for(const [out,err,accepted] of [[524288,524287,true],[524288,524288,true],[524288,524289,false],[524289,524288,false],[524289,524289,false]]){
      process.env.WARM_SHIM_OUT=String(out);process.env.WARM_SHIM_ERR=String(err);
      let expected,failed=false,reason;try{expected=verifyGh51WarmPilotSummarizer(root,commit);}catch(error){failed=true;reason=error.message.slice(0,200);}
      assert.equal(failed,!accepted,`JS ${out}+${err}: ${reason}`);
      const host=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-source',root],{input:JSON.stringify({planCommit:commit}),encoding:'utf8',timeout:15000});
      if(failed){assert.equal(host.status,1,`${out}+${err}`);assert.equal(host.stderr.trim(),'invalid-input');}
      else{assert.equal(host.status,0,host.stderr);assert.equal(host.stdout,JSON.stringify(expected)+'\n');}
    }
  } finally {for(const [key,value] of Object.entries(previous)){if(value===undefined)delete process.env[key];else process.env[key]=value;}rmSync(root,{recursive:true,force:true});rmSync(shim,{recursive:true,force:true});}
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {copyFileSync,mkdtempSync,readFileSync,readdirSync,rmSync,writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {restoreReference} from '../tools/gh164-offline-reference.mjs';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';
import {gh51WarmPilotPlanRules} from '../tools/gh51-warm-pilot.mjs';
import {buildGh51PilotPlan} from '../tools/gh51-pilot-plan.mjs';

test('GH-164 archived JS restores offline and matches live JS and F#', {timeout:180000},async()=>{
 const dest=mkdtempSync(join(tmpdir(),'gh164-reference-'));
 try{
  restoreReference(dest);
  const lock=JSON.parse(readFileSync(join(dest,'public-playground/package-lock.json')));
  const packageBytes=readFileSync('tests/fixtures/measurement-host/js-reference/playwright-core-1.56.1.tgz');
  assert.equal('sha512-'+createHash('sha512').update(packageBytes).digest('base64'),lock.packages['node_modules/playwright-core'].integrity);
  assert.equal(JSON.parse(readFileSync(join(dest,'node_modules/playwright-core/package.json'))).version,'1.56.1');
  const playwright=await import(pathToFileURL(join(dest,'node_modules/playwright-core/index.mjs')));assert.ok(playwright.chromium);
  const formal=await import(pathToFileURL(join(dest,'tools/gh51-formal.mjs'))),warm=await import(pathToFileURL(join(dest,'tools/gh51-warm-pilot.mjs')));
  const pilot=await import(pathToFileURL(join(dest,'tools/gh51-pilot-plan.mjs')));
  const options={commit:'a'.repeat(40),node:'C:\\gh51\\node.exe',browser:'C:\\gh51\\browser.exe',playwright:'C:\\gh51\\index.mjs',inputs:[],external:[],host:{os:'Windows',cpu:'CPU',runtime:'node v22.14.0'},browserVersion:'1',tools:'playwright-core 1.56.1',privacy:{home:'C:\\Users\\alice',user:'alice'}};
  assert.deepEqual(pilot.buildGh51PilotPlan(options),buildGh51PilotPlan(options));
  for(const fn of [pilot.buildGh51PilotPlan,buildGh51PilotPlan])assert.throws(()=>fn({...options,cache:'warm',warmup:1}),/warm-ups/);
  assert.deepEqual(warm.gh51WarmPilotPlanRules(),gh51WarmPilotPlanRules());
  const host=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-rules'],{input:JSON.stringify(warm.gh51WarmPilotPlanRules()),encoding:'utf8',timeout:30000});
  assert.equal(host.status,0,host.stderr);assert.equal(host.stdout,'true\n');
  const plan=JSON.parse(readFileSync(join(dest,'docs/benchmarks/gh-51/formal-2026-12-14.json')));
  const golden=JSON.parse(readFileSync('tests/fixtures/measurement-host/js-reference/formal-expected.json'));
  assert.equal(golden.sourceCommit,'ec20b5d7cb738023378ae888cb223276e56ba537');assert.equal(golden.nodeVersion,'22.14.0');
  for(let attempt=0;attempt<6;attempt++){
   const ev=JSON.parse(readFileSync(join(dest,`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`)));
   const input={plan,series:plan.series[0],attempt,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
   for(const state of ['original','not-run']){
    const value=structuredClone(input);if(state==='not-run')value.processRecords[0].status='not-run';
    const select=x=>({blockValid:x.blockValid,invalidReasons:x.invalidReasons,stop:x.stop});
    const saved=select(formal.classifyGh51FormalAttempt(plan,value.series,attempt,value)),live=select(classifyGh51FormalAttempt(plan,value.series,attempt,value));
    assert.deepEqual(saved,live,`${attempt}/${state}`);
    const expected=golden.cases.find(x=>x.attempt===attempt&&x.state===state);assert.ok(expected);
    const sha=bytes=>createHash('sha256').update(bytes).digest('hex');
    assert.equal(sha(JSON.stringify(value)),expected.inputSha256);assert.equal(sha(Buffer.from(expected.stdoutBase64,'base64')),expected.stdoutSha256);
    assert.equal(JSON.stringify(saved)+'\n',Buffer.from(expected.stdoutBase64,'base64').toString('utf8'));
    const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-attempt-validity'],{input:JSON.stringify(value),encoding:'utf8',timeout:30000});
    assert.equal(result.status,expected.exitCode,result.stderr);assert.equal(result.stderr,expected.stderr);assert.equal(result.stdout,JSON.stringify(saved)+'\n',`${attempt}/${state}`);
   }
  }
  // Replay altered process and isolation evidence against the restored implementation.
  // These cases do not rely on live JS as the sole oracle after source deletion.
  for(let attempt=0;attempt<6;attempt++) {
   const evidence=JSON.parse(readFileSync(join(dest,`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`)));
   const base={plan,series:plan.series[0],attempt,processRecords:evidence.processRecords,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter};
   const cases=[
    ['timeout',x=>x.processRecords[0].status='timeout'],
    ['missing status',x=>delete x.processRecords[0].status],
    ['missing cleanup',x=>delete x.processRecords[0].treeCleanup],
    ['missing isolation after',x=>delete x.isolationAfter],
    ['missing fixed after',x=>delete x.fixedAfter],
    ['missing isolation method',x=>delete x.isolation.method],
    ['unconfirmed cleanup',x=>x.processRecords[0].treeCleanup='unverified'],
    ['isolation changed',x=>x.isolationAfter='changed'],
    ['fixed input changed',x=>x.fixedAfter.inputs='changed'],
    ['fixed source dirty',x=>x.fixedAfter.source='dirty'],
    ['invalid collector JSON',x=>x.processRecords[0].stdoutBase64=Buffer.from('invalid JSON').toString('base64')],
    ['collector replay failed',x=>{const r=x.processRecords[0],d=JSON.parse(Buffer.from(r.stdoutBase64,'base64'));d.replayPass=false;r.stdoutBase64=Buffer.from(JSON.stringify(d)).toString('base64');}],
    ['collector frame mismatch',x=>{const r=x.processRecords[0],d=JSON.parse(Buffer.from(r.stdoutBase64,'base64'));d.frameSha256='b'.repeat(64);r.stdoutBase64=Buffer.from(JSON.stringify(d)).toString('base64');}],
   ];
   for(const [label,mutate] of cases) {
    const input=structuredClone(base);mutate(input);
    const select=x=>({blockValid:x.blockValid,invalidReasons:x.invalidReasons,stop:x.stop});
    const archived=select(formal.classifyGh51FormalAttempt(input.plan,input.series,attempt,input));
    const live=select(classifyGh51FormalAttempt(input.plan,input.series,attempt,input));
    assert.deepEqual(archived,live,`${attempt}/${label} live`);
    const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-attempt-validity'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    if(label==='invalid collector JSON') {
     // The F# CLI requires valid JSON in decoded collector output.
     assert.equal(result.status,1,`${attempt}/${label}`);
     assert.equal(result.stderr,'invalid-input\n',`${attempt}/${label}`);
     assert.equal(result.stdout,'',`${attempt}/${label}`);
    } else {
     assert.equal(result.status,0,`${attempt}/${label}: ${result.stderr}`);
     assert.equal(result.stderr,'',`${attempt}/${label}`);
     assert.equal(result.stdout,JSON.stringify(archived)+'\n',`${attempt}/${label} archived`);
    }
   }
  }
  const ev=JSON.parse(readFileSync(join(dest,'docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json')));
  const changed=structuredClone(plan);changed.target.workload='x';
  const input={plan:changed,series:changed.series[0],attempt:0,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
  for(const record of input.processRecords){const item=JSON.parse(Buffer.from(record.stdoutBase64,'base64'));item.workload='x';item.unverified=[{toString:null}];record.stdoutBase64=Buffer.from(JSON.stringify(item)).toString('base64');}
  assert.equal(createHash('sha256').update(JSON.stringify(input)).digest('hex'),golden.exceptionCase.inputSha256);
  const sameError=error=>error.name===golden.exceptionCase.js.name&&error.message===golden.exceptionCase.js.message;
  assert.throws(()=>formal.classifyGh51FormalAttempt(changed,input.series,0,input),sameError);
  assert.throws(()=>classifyGh51FormalAttempt(changed,input.series,0,input),sameError);
  const invalid=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-attempt-validity'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
  assert.equal(invalid.status,golden.exceptionCase.host.exitCode);assert.equal(invalid.stdout,golden.exceptionCase.host.stdout);assert.equal(invalid.stderr,golden.exceptionCase.host.stderr);
 }finally{rmSync(dest,{recursive:true,force:true});}
});

test('GH-164 reference restore refuses non-empty destinations',()=>{
 const dest=mkdtempSync(join(tmpdir(),'gh164-nonempty-'));
 try {writeFileSync(join(dest,'existing'),'preserve');assert.throws(()=>restoreReference(dest),/empty directory/);assert.equal(readFileSync(join(dest,'existing'),'utf8'),'preserve');}
 finally {rmSync(dest,{recursive:true,force:true});}
});

test('GH-164 reference restore refuses a modified archive before extraction',()=>{
 const dest=mkdtempSync(join(tmpdir(),'gh164-dest-')),source=mkdtempSync(join(tmpdir(),'gh164-source-'));
 try {
  copyFileSync('tests/fixtures/measurement-host/js-reference/manifest.json',join(source,'manifest.json'));
  writeFileSync(join(source,'ec20b5d.tar.gz'),'tampered');
  assert.throws(()=>restoreReference(dest,source),/archive hash mismatch/);
  assert.deepEqual(readdirSync(dest),[]);
 } finally {rmSync(dest,{recursive:true,force:true});rmSync(source,{recursive:true,force:true});}
});

test('GH-164 extraction uses the verified bytes after archive replacement',()=>{
 const dest=mkdtempSync(join(tmpdir(),'gh164-race-dest-')),source=mkdtempSync(join(tmpdir(),'gh164-race-src-'));
 try {
  for(const name of ['manifest.json','ec20b5d.tar.gz','playwright-core-1.56.1.tgz'])copyFileSync(join('tests/fixtures/measurement-host/js-reference',name),join(source,name));
  const seen=[];
  restoreReference(dest,source,{afterVerified:(name)=>{seen.push(name);writeFileSync(join(source,name),'replaced after verification');}});
  assert.deepEqual(seen,['ec20b5d.tar.gz','playwright-core-1.56.1.tgz']);
  assert.equal(JSON.parse(readFileSync(join(dest,'node_modules/playwright-core/package.json'))).version,'1.56.1');
  assert.ok(readFileSync(join(dest,'tools/gh51-formal.mjs')).length>0);
 } finally {rmSync(dest,{recursive:true,force:true});rmSync(source,{recursive:true,force:true});}
});

test('GH-164 path reopening fails after the same post-verification replacement',()=>{
 const dest=mkdtempSync(join(tmpdir(),'gh164-legacy-dest-')),source=mkdtempSync(join(tmpdir(),'gh164-legacy-src-'));
 try {
  const original='tests/fixtures/measurement-host/js-reference/ec20b5d.tar.gz',path=join(source,'ec20b5d.tar.gz');
  copyFileSync(original,path);
  const bytes=readFileSync(path),manifest=JSON.parse(readFileSync('tests/fixtures/measurement-host/js-reference/manifest.json'));
  assert.equal(createHash('sha256').update(bytes).digest('hex'),manifest.archiveSha256);
  writeFileSync(path,'replaced after verification');
  const legacy=spawnSync('tar',['-xzf',path,'-C',dest],{encoding:'utf8',timeout:30000});
  assert.ifError(legacy.error);assert.ok(Number.isInteger(legacy.status)&&legacy.status!==0);assert.deepEqual(readdirSync(dest),[]);
 } finally {rmSync(dest,{recursive:true,force:true});rmSync(source,{recursive:true,force:true});}
});

test('GH-164 archived block reader reproduces original and changed evidence offline', {timeout:120000}, async()=>{
 const dest=mkdtempSync(join(tmpdir(),'gh164-block-reference-'));
 try {
  restoreReference(dest);
  const {readGh51BlockEvidence}=await import(pathToFileURL(join(dest,'tools/gh51-summary.mjs')));
  const original=JSON.parse(readFileSync(join(dest,'docs/benchmarks/gh-51/pilot-20261211/block-0.jsonl.processes.json')));
  const planId=original.freeze.planId,runId=original.runId;
  const variants=[['original',original],['wrong run',{...original,runId:'wrong'}],['wrong plan',{...original,freeze:{...original.freeze,planId:'0'.repeat(64)}}],['missing start',{...original,start:null}],['wrong block',{...original,blockIndex:'0'}]];
  for(const [label,value] of variants) {
   const bytes=Buffer.from(JSON.stringify(value)),sha256=createHash('sha256').update(bytes).digest('hex'),path=join(dest,'evidence.json');
   writeFileSync(path,bytes);
   let expected;try {expected=JSON.stringify(await readGh51BlockEvidence({path:'block',processes:{path,sha256}},{planId,runId}))+'\n';}catch {expected=null;}
   assert.equal(expected===null,label!=='original',label);
   const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-evidence'],{input:JSON.stringify({evidenceBase64:bytes.toString('base64'),sha256,planId,runId}),encoding:'utf8',timeout:30000});
   assert.equal(actual.status,expected===null?1:0,`${label}: ${actual.stderr}`);
   assert.equal(actual.stdout,expected??'',label);
   assert.equal(actual.stderr,expected===null?'invalid-input\n':'',label);
  }
 } finally {rmSync(dest,{recursive:true,force:true});}
});

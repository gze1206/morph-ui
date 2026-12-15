import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtemp, readFile, rm} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {writeGh51RawSamples, readGh51RawSamples, gh51PairedSummary} from '../tools/phase2-benchmark.mjs';

test.before(() => {
  const build=spawnSync('dotnet',['build','tools/MeasurementHost','--disable-build-servers','--nologo'],{encoding:'utf8',timeout:120000});
  assert.equal(build.status,0,build.stderr || build.stdout);
});

// GH-164 AC-6: old JS and F# must write the same bytes and read each other's files.
test('GH-164 AC-6 fixed raw JSONL bytes and existing consumer round trip', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'morph-jsonl-'));
  try {
    const header = {planId:'a'.repeat(64), runId:'실행-1'};
    const samples = [{engine:'threejs',workload:'hud',stage:'display',group:'off',block:0,position:0,order:['off','on'],cache:'warm',metric:'frame-ms',unit:'ms',status:'ok',value:0.000001},
      {engine:'threejs',workload:'hud',stage:'display',group:'on',block:0,position:1,order:['off','on'],cache:'warm',metric:'frame-ms',unit:'ms',status:'failed',value:null,reason:'실패\n종료'}];
    const jsPath = join(dir,'js.jsonl'), fsPath = join(dir,'fs.jsonl');
    await writeGh51RawSamples(jsPath, header, samples);
    const write = spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-write',fsPath],{input:JSON.stringify({header,samples}),encoding:'utf8',timeout:120000});
    assert.equal(write.status,0,write.stderr);
    const bytes = await readFile(fsPath), reference = await readFile(jsPath);
    assert.deepEqual(bytes,reference);
    const fields=Object.fromEntries(Array.from({length:1000},(_,i)=>[`${String(i).padStart(3,'0')}${'x'.repeat(15)}`,i]));
    const extra=Array.from({length:100},()=>fields), large=JSON.stringify({header,samples,extra}), largePath=join(dir,'large.jsonl');
    const started=performance.now();
    const largeWrite=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-write',largePath],{input:large,encoding:'utf8',timeout:30000});
    assert.equal(largeWrite.status,0,largeWrite.stderr);
    assert.deepEqual(await readFile(largePath),reference);
    console.log(`jsonl-write bytes=${Buffer.byteLength(large)} elapsed_ms=${Math.round(performance.now()-started)}`);
    const expected = {...header,sha256:createHash('sha256').update(reference).digest('hex')};
    const loaded=await readGh51RawSamples(fsPath, expected);
    assert.deepEqual(loaded,{header,samples});
    const config={groups:['off','on'],baseline:'off',candidate:'on',direction:'lower-is-better',attempts:1,
      scope:{engine:'threejs',workload:'hud',stage:'display',cache:'warm',metric:'frame-ms',unit:'ms'}};
    const comparison=gh51PairedSummary(loaded.header,config,loaded.samples);
    assert.equal(comparison.excludedCount,1);
    const read = spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-read',jsPath],{input:JSON.stringify(expected),encoding:'utf8',timeout:120000});
    assert.equal(read.status,0,read.stderr);
    assert.deepEqual(JSON.parse(read.stdout),{header,samples});
    const largeReadInput=JSON.stringify({...expected,extra}), readStarted=performance.now();
    const largeRead=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-read',jsPath],{input:largeReadInput,encoding:'utf8',timeout:30000});
    assert.equal(largeRead.status,0,largeRead.stderr);
    assert.deepEqual(JSON.parse(largeRead.stdout),loaded);
    console.log(`jsonl-read bytes=${Buffer.byteLength(largeReadInput)} elapsed_ms=${Math.round(performance.now()-readStarted)}`);
  } finally { await rm(dir,{recursive:true,force:true}); }
});

// GH-164 AC-6: valid UTF-16 values, including lone surrogates, preserve JS JSON bytes.
test('GH-164 AC-6 preserves escaped lone surrogate strings', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'morph-jsonl-surrogate-'));
  try {
    const header = {planId:'b'.repeat(64), runId:'run-\ud800'};
    const samples = [{engine:'threejs',workload:'hud',stage:'display',group:'off',block:0,position:0,order:['off','on'],cache:'cold',metric:'frame-ms',unit:'ms',status:'failed',value:null,reason:'\ud800'}];
    const jsPath=join(dir,'js.jsonl'), fsPath=join(dir,'fs.jsonl');
    await writeGh51RawSamples(jsPath,header,samples);
    const run=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-write',fsPath],{input:JSON.stringify({header,samples}),encoding:'utf8',timeout:120000});
    assert.equal(run.status,0,run.stderr);
    const bytes=await readFile(fsPath);
    assert.deepEqual(bytes,await readFile(jsPath));
    const expected={...header,sha256:createHash('sha256').update(bytes).digest('hex')};
    const read=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-read',jsPath],{input:JSON.stringify(expected),encoding:'utf8',timeout:120000});
    assert.equal(read.status,0,read.stderr);
    assert.deepEqual(JSON.parse(read.stdout),{header,samples});
  } finally { await rm(dir,{recursive:true,force:true}); }
});

// GH-164 AC-6: both readers reject damaged or mismatched evidence and the writer never overwrites.
test('GH-164 AC-6 rejects invalid records, noncanonical bytes and overwrites', async () => {
  const {writeFile} = await import('node:fs/promises');
  const dir=await mkdtemp(join(tmpdir(),'morph-jsonl-invalid-'));
  try {
    const header={planId:'c'.repeat(64),runId:'run-1'};
    const sample={engine:'threejs',workload:'hud',stage:'display',group:'off',block:0,position:0,order:['off','on'],cache:'cold',metric:'frame-ms',unit:'ms',status:'ok',value:1};
    const source=join(dir,'source.jsonl'), target=join(dir,'target.jsonl');
    await writeGh51RawSamples(source,header,[sample]);
    const bytes=await readFile(source), runWrite=(path,body)=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-write',path],{input:JSON.stringify(body),encoding:'utf8',timeout:120000});
    await writeFile(target,'keep');
    const exists=runWrite(target,{header,samples:[sample]});assert.equal(exists.status,1);assert.equal(exists.stderr.trim(),'raw-output-exists');
    assert.equal((await readFile(target)).toString(),'keep');
    await assert.rejects(writeGh51RawSamples(target,header,[sample]));
    const badSample={...sample,position:1};
    await assert.rejects(writeGh51RawSamples(join(dir,'bad-js'),header,[badSample]));
    const bad=runWrite(join(dir,'bad-fs'),{header,samples:[badSample]});assert.equal(bad.status,1);assert.equal(bad.stderr.trim(),'raw-invalid-sample');
    const cases=[
      ['no-final-newline',bytes.subarray(0,-1)],
      ['crlf',Buffer.from(bytes.toString('utf8').replaceAll('\n','\r\n'))],
      ['bom',Buffer.concat([Buffer.from([0xef,0xbb,0xbf]),bytes])],
      ['duplicate',Buffer.from(bytes.toString('utf8').replace('"value":1','"value":2,"value":1'))],
      ['invalid-utf8',Buffer.from([0x22,0xff,0x22,0x0a])],
      ['empty-line',Buffer.concat([bytes,Buffer.from('\n')])],
      ['space-line',Buffer.concat([bytes,Buffer.from('   \n')])],
    ];
    for (const [name,data] of cases) {
      const path=join(dir,name); await writeFile(path,data);
      const expected={...header,sha256:createHash('sha256').update(data).digest('hex')};
      await assert.rejects(readGh51RawSamples(path,expected),undefined,name);
      const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-read',path],{input:JSON.stringify(expected),encoding:'utf8',timeout:120000});
      assert.equal(result.status,1,name);
      const expectedCode=['crlf','bom','duplicate'].includes(name)?'raw-noncanonical':'raw-invalid-jsonl';
      assert.equal(result.stderr.trim(),expectedCode,name);
    }
    const wrongRun={...header,runId:'other',sha256:createHash('sha256').update(bytes).digest('hex')};
    await assert.rejects(readGh51RawSamples(source,wrongRun));
    const wrongHeader=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-read',source],{input:JSON.stringify(wrongRun),encoding:'utf8',timeout:120000});
    assert.equal(wrongHeader.status,1);
    assert.equal(wrongHeader.stderr.trim(),'raw-header-mismatch');
    const expected={...header,sha256:'0'.repeat(64)};
    await assert.rejects(readGh51RawSamples(source,expected));
    const mismatch=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-read',source],{input:JSON.stringify(expected),encoding:'utf8',timeout:120000});
    assert.equal(mismatch.status,1);
    assert.equal(mismatch.stderr.trim(),'raw-hash-mismatch');
  } finally { await rm(dir,{recursive:true,force:true}); }
});

// GH-164 AC-6: JS trim and .NET whitespace classifications differ at NEL and BOM.
test('GH-164 AC-6 uses JavaScript whitespace for required fields', async () => {
  const dir=await mkdtemp(join(tmpdir(),'morph-jsonl-space-'));
  try {
    const header={planId:'d'.repeat(64),runId:'\u0085'};
    const samples=[{engine:'threejs',workload:'hud',stage:'display',group:'off',block:0,position:0,order:['off','on'],cache:'cold',metric:'frame-ms',unit:'ms',status:'ok',value:1}];
    await writeGh51RawSamples(join(dir,'js'),header,samples);
    const run=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-write',join(dir,'fs')],{input:JSON.stringify({header,samples}),encoding:'utf8',timeout:120000});
    assert.equal(run.status,0,run.stderr);
    assert.deepEqual(await readFile(join(dir,'fs')),await readFile(join(dir,'js')));
    await assert.rejects(writeGh51RawSamples(join(dir,'bad-js'),{...header,runId:'\ufeff'},samples));
    const bad=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-write',join(dir,'bad-fs')],{input:JSON.stringify({header:{...header,runId:'\ufeff'},samples}),encoding:'utf8',timeout:120000});
    assert.equal(bad.status,1);
  } finally { await rm(dir,{recursive:true,force:true}); }
});

// GH-164 AC-6: both writers reject records above the 16 MiB raw evidence limit before creating output.
test('GH-164 AC-6 enforces the raw JSONL size limit', async () => {
  const dir=await mkdtemp(join(tmpdir(),'morph-jsonl-limit-'));
  try {
    const header={planId:'e'.repeat(64),runId:'run-1'};
    const sample={engine:'threejs',workload:'hud',stage:'display',group:'off',block:0,position:0,order:['off','on'],cache:'cold',metric:'frame-ms',unit:'ms',status:'failed',value:null,reason:'x'};
    const base=Buffer.byteLength(JSON.stringify({type:'header',...header})+'\n'+JSON.stringify({type:'sample',...sample})+'\n')-1;
    sample.reason='x'.repeat(16*1024*1024+1-base);
    const jsPath=join(dir,'js'),fsPath=join(dir,'fs');
    await assert.rejects(writeGh51RawSamples(jsPath,header,[sample]),/size/i);
    const run=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-write',fsPath],{input:JSON.stringify({header,samples:[sample]}),encoding:'utf8',timeout:120000});
    assert.equal(run.status,1);
    await assert.rejects(readFile(jsPath));
    await assert.rejects(readFile(fsPath));
  } finally { await rm(dir,{recursive:true,force:true}); }
});

// GH-164 AC-6: every committed warm-pilot block remains readable and byte-stable across implementations.
test('GH-164 AC-6 round trips archived warm-pilot JSONL', async () => {
  const {readdir} = await import('node:fs/promises');
  const root='docs/benchmarks/gh-51/pilot-20261212w60';
  const files=(await readdir(root)).filter(name=>name.endsWith('.jsonl')).sort();
  assert.equal(files.length,30);
  const dir=await mkdtemp(join(tmpdir(),'morph-jsonl-archive-'));
  try {
    const dll='tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';
    for (const name of files) {
      const source=join(root,name), bytes=await readFile(source), first=JSON.parse(bytes.toString('utf8').split('\n')[0]);
      const expected={planId:first.planId,runId:first.runId,sha256:createHash('sha256').update(bytes).digest('hex')};
      const loaded=await readGh51RawSamples(source,expected);
      const read=spawnSync('dotnet',[dll,'jsonl-read',source],{input:JSON.stringify(expected),encoding:'utf8',timeout:30000});
      assert.equal(read.status,0,`${name}: ${read.stderr}`);
      assert.deepEqual(JSON.parse(read.stdout),loaded,name);
      const output=join(dir,name);
      const write=spawnSync('dotnet',[dll,'jsonl-write',output],{input:JSON.stringify(loaded),encoding:'utf8',timeout:30000});
      assert.equal(write.status,0,`${name}: ${write.stderr}`);
      assert.deepEqual(await readFile(output),bytes,name);
      assert.deepEqual(await readGh51RawSamples(output,expected),loaded,name);
    }
  } finally { await rm(dir,{recursive:true,force:true}); }
});

// GH-164 AC-6: the exact 16 MiB boundary is accepted with identical bytes.
test('GH-164 AC-6 accepts raw JSONL at the size limit', async () => {
  const dir=await mkdtemp(join(tmpdir(),'morph-jsonl-exact-'));
  try {
    const header={planId:'f'.repeat(64),runId:'run-1'};
    const sample={engine:'threejs',workload:'hud',stage:'display',group:'off',block:0,position:0,order:['off','on'],cache:'cold',metric:'frame-ms',unit:'ms',status:'failed',value:null,reason:'x'};
    const base=Buffer.byteLength(JSON.stringify({type:'header',...header})+'\n'+JSON.stringify({type:'sample',...sample})+'\n')-1;
    sample.reason='x'.repeat(16*1024*1024-base);
    const js=join(dir,'js'),fs=join(dir,'fs');
    await writeGh51RawSamples(js,header,[sample]);
    const run=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-write',fs],{input:JSON.stringify({header,samples:[sample]}),encoding:'utf8',timeout:120000});
    assert.equal(run.status,1);
    assert.equal(run.stderr.trim(),'invalid-input');
    const jsBytes=await readFile(js);
    assert.equal(jsBytes.length,16*1024*1024);
    const expected={...header,sha256:createHash('sha256').update(jsBytes).digest('hex')};
    const loaded=await readGh51RawSamples(js,expected);
    const read=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-read',js],{input:JSON.stringify(expected),encoding:'utf8',timeout:120000,maxBuffer:20*1024*1024});
    assert.equal(read.status,0,read.stderr);
    assert.equal(JSON.parse(read.stdout).samples[0].reason.length,loaded.samples[0].reason.length);
    const oversized=Buffer.concat([jsBytes,Buffer.from('x')]);
    const {writeFile}=await import('node:fs/promises');await writeFile(fs,oversized);
    const tooBig={...header,sha256:createHash('sha256').update(oversized).digest('hex')};
    await assert.rejects(readGh51RawSamples(fs,tooBig),/size/i);
    const rejected=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-read',fs],{input:JSON.stringify(tooBig),encoding:'utf8',timeout:120000});
    assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'raw-too-large');
  } finally { await rm(dir,{recursive:true,force:true}); }
});

// GH-164 AC-6: evidence readers reject symbolic links instead of following them.
test('GH-164 AC-6 rejects a symbolic-link evidence path', async t => {
  const {symlink} = await import('node:fs/promises');
  const dir=await mkdtemp(join(tmpdir(),'morph-jsonl-link-'));
  try {
    const header={planId:'a'.repeat(64),runId:'run-1'};
    const samples=[{engine:'threejs',workload:'hud',stage:'display',group:'off',block:0,position:0,order:['off','on'],cache:'cold',metric:'frame-ms',unit:'ms',status:'ok',value:1}];
    const source=join(dir,'source'),link=join(dir,'link');
    await writeGh51RawSamples(source,header,samples);
    try { await symlink(source,link,'file'); }
    catch (error) { if (['EPERM','EACCES','ENOSYS'].includes(error.code)) { t.skip('symbolic links unavailable'); return; } throw error; }
    const expected={...header,sha256:createHash('sha256').update(await readFile(source)).digest('hex')};
    await assert.rejects(readGh51RawSamples(link,expected));
    const run=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-read',link],{input:JSON.stringify(expected),encoding:'utf8',timeout:120000});
    assert.equal(run.status,1,run.stderr);
    assert.equal(run.stderr.trim(),'invalid-raw-file');
    const dangling=join(dir,'dangling');
    await symlink(join(dir,'missing'),dangling,'file');
    const write=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-write',dangling],{input:JSON.stringify({header,samples}),encoding:'utf8',timeout:120000});
    assert.equal(write.status,1);
    assert.equal(write.stderr.trim(),'raw-output-exists');
    await assert.rejects(readFile(join(dir,'missing')), {code:'ENOENT'});
  } finally { await rm(dir,{recursive:true,force:true}); }
});

// GH-164 AC-6: Unix FIFO evidence must fail promptly rather than block the reader.
test('GH-164 AC-6 rejects FIFO evidence without blocking', {skip:process.platform!=='linux'}, async () => {
  const {execFileSync} = await import('node:child_process');
  const dir=await mkdtemp(join(tmpdir(),'morph-jsonl-fifo-'));
  try {
    const fifo=join(dir,'fifo'); execFileSync('mkfifo',[fifo]);
    const expected={planId:'a'.repeat(64),runId:'run-1',sha256:'a'.repeat(64)};
    await assert.rejects(readGh51RawSamples(fifo,expected),/file/i);
    const run=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-read',fifo],{input:JSON.stringify(expected),encoding:'utf8',timeout:5000});
    assert.equal(run.status,1,`timed out or failed abnormally: ${run.error}`);
    assert.match(run.stderr,/invalid-raw-file/);
  } finally { await rm(dir,{recursive:true,force:true}); }
});

// GH-164 AC-6: read failures identify the rejected property of the evidence.
test('GH-164 AC-6 reports raw hash and canonical error categories', async () => {
  const {writeFile}=await import('node:fs/promises');
  const dir=await mkdtemp(join(tmpdir(),'morph-jsonl-errors-'));
  try {
    const header={planId:'a'.repeat(64),runId:'run-1'};
    const samples=[{engine:'threejs',workload:'hud',stage:'display',group:'off',block:0,position:0,order:['off','on'],cache:'cold',metric:'frame-ms',unit:'ms',status:'ok',value:1}];
    const path=join(dir,'data');await writeGh51RawSamples(path,header,samples);
    const original=await readFile(path),cmd=expected=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-read',path],{input:JSON.stringify(expected),encoding:'utf8',timeout:30000});
    let run=cmd({...header,sha256:'0'.repeat(64)});assert.equal(run.status,1);assert.equal(run.stderr.trim(),'raw-hash-mismatch');
    const changed=Buffer.from(original.toString('utf8').replaceAll('\n','\r\n'));await writeFile(path,changed);
    run=cmd({...header,sha256:createHash('sha256').update(changed).digest('hex')});assert.equal(run.status,1);assert.equal(run.stderr.trim(),'raw-noncanonical');
  } finally { await rm(dir,{recursive:true,force:true}); }
});

// GH-164 AC-6: a character device is not a regular evidence file.
test('GH-164 AC-6 rejects device evidence without reading it', {skip:process.platform!=='linux'}, async () => {
  const expected={planId:'a'.repeat(64),runId:'run-1',sha256:'a'.repeat(64)};
  await assert.rejects(readGh51RawSamples('/dev/zero',expected),/file/i);
  const run=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','jsonl-read','/dev/zero'],{input:JSON.stringify(expected),encoding:'utf8',timeout:5000});
  assert.equal(run.status,1,`timed out or failed abnormally: ${run.error}`);
  assert.equal(run.stderr.trim(),'invalid-raw-file');
});

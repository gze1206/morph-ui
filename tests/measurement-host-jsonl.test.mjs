import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtemp, readFile, rm} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {writeGh51RawSamples, readGh51RawSamples} from '../tools/phase2-benchmark.mjs';

// GH-164 AC-6: old JS and F# must write the same bytes and read each other's files.
test('GH-164 AC-6 fixed raw JSONL bytes and existing consumer round trip', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'morph-jsonl-'));
  try {
    const header = {planId:'a'.repeat(64), runId:'실행-1'};
    const samples = [{engine:'threejs',workload:'hud',stage:'display',group:'off',block:0,position:0,order:['off','on'],cache:'warm',metric:'frame-ms',unit:'ms',status:'ok',value:0.000001},
      {engine:'threejs',workload:'hud',stage:'display',group:'on',block:0,position:1,order:['off','on'],cache:'warm',metric:'frame-ms',unit:'ms',status:'failed',value:null,reason:'실패\n종료'}];
    const jsPath = join(dir,'js.jsonl'), fsPath = join(dir,'fs.jsonl');
    await writeGh51RawSamples(jsPath, header, samples);
    const write = spawnSync('dotnet',['run','--project','tools/MeasurementHost','--','jsonl-write',fsPath],{input:JSON.stringify({header,samples}),encoding:'utf8',timeout:120000});
    assert.equal(write.status,0,write.stderr);
    const bytes = await readFile(fsPath), reference = await readFile(jsPath);
    assert.deepEqual(bytes,reference);
    const expected = {...header,sha256:createHash('sha256').update(reference).digest('hex')};
    assert.deepEqual(await readGh51RawSamples(fsPath, expected),{header,samples});
    const read = spawnSync('dotnet',['run','--project','tools/MeasurementHost','--','jsonl-read',jsPath],{input:JSON.stringify(expected),encoding:'utf8',timeout:120000});
    assert.equal(read.status,0,read.stderr);
    assert.deepEqual(JSON.parse(read.stdout),{header,samples});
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
    const run=spawnSync('dotnet',['run','--project','tools/MeasurementHost','--','jsonl-write',fsPath],{input:JSON.stringify({header,samples}),encoding:'utf8',timeout:120000});
    assert.equal(run.status,0,run.stderr);
    const bytes=await readFile(fsPath);
    assert.deepEqual(bytes,await readFile(jsPath));
    const expected={...header,sha256:createHash('sha256').update(bytes).digest('hex')};
    const read=spawnSync('dotnet',['run','--project','tools/MeasurementHost','--','jsonl-read',jsPath],{input:JSON.stringify(expected),encoding:'utf8',timeout:120000});
    assert.equal(read.status,0,read.stderr);
    assert.deepEqual(JSON.parse(read.stdout),{header,samples});
  } finally { await rm(dir,{recursive:true,force:true}); }
});

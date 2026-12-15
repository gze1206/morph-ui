import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {readFile,mkdtemp,rm,cp,writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {readGh51RawSamples,writeGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {summarizeGh51FormalRun} from '../tools/gh51-formal-summary.mjs';
const hash=bytes=>createHash('sha256').update(bytes).digest('hex');
const dll='tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';

// GH-164 AC-1 and AC-6: the formal summary consumes F#-written archived raw files.
test('GH-164 AC-1 formal archived consumer accepts F# raw files',async()=>{
  const tmp=await mkdtemp(join(tmpdir(),'morph-formal-consumer-'));
  try {
    const source='docs/benchmarks/gh-51/formal-20261214a',runRef=source,runDir=join(tmp,'run');
    const planBytes=await readFile('docs/benchmarks/gh-51/formal-2026-12-14.json');
    const freeze=JSON.parse(await readFile(`${source}/freeze.json`)),planId=hash(planBytes),runId='formal-20261214a';
    await cp(source,runDir,{recursive:true});
    const expected=await summarizeGh51FormalRun({planBytes,freeze,runDir:source,runRef});
    for(const name of ['cold-0','cold-1']) {
      const input=`${source}/${name}.jsonl`,target=join(runDir,`${name}.jsonl`),bytes=await readFile(input);
      const raw=await readGh51RawSamples(input,{planId,runId,sha256:hash(bytes)});
      await rm(target);
      const write=spawnSync('dotnet',[dll,'jsonl-write',target],{input:JSON.stringify(raw),encoding:'utf8',timeout:30000});
      assert.equal(write.status,0,write.stderr);assert.deepEqual(await readFile(target),bytes);
      assert.deepEqual(await readGh51RawSamples(target,{planId,runId,sha256:hash(bytes)}),raw);
    }
    assert.deepEqual(await summarizeGh51FormalRun({planBytes,freeze,runDir,runRef}),expected);
    const first=await readFile(join(runDir,'cold-0.jsonl')),second=await readFile(join(runDir,'cold-1.jsonl'));
    for(const [name,bytes] of [['cold-0',second],['cold-1',first]]) {
      const path=join(runDir,`${name}.jsonl`),saved=await readFile(path);await writeFile(path,bytes);
      await assert.rejects(summarizeGh51FormalRun({planBytes,freeze,runDir,runRef}));await writeFile(path,saved);
    }
    const evidence0=await readFile(join(runDir,'cold-0.jsonl.processes.json'));
    const evidence1=await readFile(join(runDir,'cold-1.jsonl.processes.json'));
    for(const [name,bytes] of [['cold-0',evidence1],['cold-1',evidence0]]) {
      const path=join(runDir,`${name}.jsonl.processes.json`),saved=await readFile(path);await writeFile(path,bytes);
      await assert.rejects(summarizeGh51FormalRun({planBytes,freeze,runDir,runRef}));await writeFile(path,saved);
    }
    const sourceRaw=await readGh51RawSamples(`${source}/cold-0.jsonl`,{planId,runId,sha256:hash(first)});
    for(const value of [null,true,'0',[]]) {
      const raw={...sourceRaw,samples:sourceRaw.samples.map((sample,i)=>i===0?{...sample,block:value}:sample)};
      await assert.rejects(writeGh51RawSamples(join(tmp,`js-${String(value)}.jsonl`),raw.header,raw.samples));
      const actual=spawnSync('dotnet',[dll,'jsonl-write',join(tmp,`fs-${String(value)}.jsonl`)],{input:JSON.stringify(raw),encoding:'utf8',timeout:30000});
      assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'raw-invalid-sample');
    }
    const reordered={samples:sourceRaw.samples,header:Object.fromEntries(Object.entries(sourceRaw.header).reverse())};
    const target=join(tmp,'reordered.jsonl'),write=spawnSync('dotnet',[dll,'jsonl-write',target],{input:JSON.stringify(reordered),encoding:'utf8',timeout:30000});
    assert.equal(write.status,0,write.stderr);
    const js=join(tmp,'reordered-js.jsonl');await writeGh51RawSamples(js,reordered.header,reordered.samples);
    assert.deepEqual(await readFile(target),await readFile(js));
    for(const [depth,accepted] of [[256,true],[257,false]]) {
      let extra=null;for(let i=0;i<depth;i++)extra=[extra];
      const actual=spawnSync('dotnet',[dll,'stringify'],{input:JSON.stringify(extra),encoding:'utf8',timeout:30000});
      assert.equal(actual.status,accepted?0:1,actual.stderr);
      if(accepted)assert.equal(actual.stdout,JSON.stringify(extra));else assert.equal(actual.stderr.trim(),'depth-limit');
    }
  } finally {await rm(tmp,{recursive:true,force:true});}
});

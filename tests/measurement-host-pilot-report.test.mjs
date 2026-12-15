import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {cp,mkdtemp,readFile,rm,writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {createHash} from 'node:crypto';
import {summarizeGh51Run} from '../tools/gh51-summary.mjs';
import {readGh51RawSamples,writeGh51RawSamples} from '../tools/phase2-benchmark.mjs';

// GH-164 AC-6: assemble preverified pilot inputs into actual JS report bytes.
test('GH-164 AC-6 compares pilot reports with actual JS', async () => {
  const tmp=await mkdtemp(join(tmpdir(),'morph-pilot-report-'));
  try {
    const original='docs/benchmarks/gh-51/pilot-20261211';
    const changed=join(tmp,'changed'); await cp(original,changed,{recursive:true});
    for(const [i,value] of [[0,null],[1,true],[2,'changed']]) {
      const path=join(changed,`block-${i}.jsonl.processes.json`);
      const evidence=JSON.parse(await readFile(path,'utf8'));
      evidence.isolationAfter=value;
      await writeFile(path,JSON.stringify(evidence)+'\n');
    }
    const planBytes=await readFile('docs/benchmarks/gh-51/pilot-2026-12-11.json');
    const plan=JSON.parse(planBytes);
    const header={planId:createHash('sha256').update(planBytes).digest('hex'),runId:'pilot-20261211'};
    const nullDir=join(tmp,'null-sample'); await cp(original,nullDir,{recursive:true});
    const rawPath=join(nullDir,'block-0.jsonl'), rawBytes=await readFile(rawPath);
    const raw=await readGh51RawSamples(rawPath,{...header,sha256:createHash('sha256').update(rawBytes).digest('hex')});
    raw.samples[0].value=null;
    await rm(rawPath); await writeGh51RawSamples(rawPath,header,raw.samples);
    const failedDir=join(tmp,'failed-sample'); await cp(original,failedDir,{recursive:true});
    const failedPath=join(failedDir,'block-0.jsonl'), failedBytes=await readFile(failedPath);
    const failedRaw=await readGh51RawSamples(failedPath,{...header,sha256:createHash('sha256').update(failedBytes).digest('hex')});
    Object.assign(failedRaw.samples[0],{status:'failed',value:null,reason:'fixture failure'});
    await rm(failedPath); await writeGh51RawSamples(failedPath,header,failedRaw.samples);
    for(const dir of [original,changed,nullDir,failedDir]) {
      const manifest=JSON.parse(await readFile(`${dir}/manifest.json`,'utf8'));
      const files=[],blocks=[];
      for(const item of manifest) {
        const path=join(dir,item.path), processPath=join(dir,item.processes.path);
        const rawBytes=await readFile(path), evidenceBytes=await readFile(processPath);
        const sha256=bytes=>createHash('sha256').update(bytes).digest('hex');
        const entry={path,sha256:sha256(rawBytes),processes:{path:processPath,sha256:sha256(evidenceBytes)}};
        files.push(entry);
        blocks.push({evidence:JSON.parse(evidenceBytes),samples:(await readGh51RawSamples(path,{...header,sha256:entry.sha256})).samples});
      }
      const expected=await summarizeGh51Run({planBytes,runId:header.runId,files});
      if(dir===changed) {
        assert.ok(expected.blocks.find(block=>block.block===0).reasons.includes('isolation not rechecked'));
        assert.ok(expected.blocks.find(block=>block.block===1).reasons.includes('isolation true'));
        assert.ok(expected.blocks.find(block=>block.block===2).reasons.includes('isolation changed'));
      }
      const input={header,plan,files,blocks};
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-report'],{input:JSON.stringify(input),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
      assert.equal(actual.status,0,actual.stderr);
      assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
      if(dir===original) {
        const reversed={...input,files:[...files].reverse(),blocks:[...blocks].reverse()};
        const reference=await summarizeGh51Run({planBytes,runId:header.runId,files:reversed.files});
        const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-report'],{input:JSON.stringify(reversed),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
        assert.equal(result.status,0,result.stderr);
        assert.equal(result.stdout,JSON.stringify(reference)+'\n');
      }
      if(dir===original && process.platform==='win32') {
        const duplicate=structuredClone(input);
        duplicate.files[0].path=join(tmp,'k0.jsonl');
        duplicate.files[1].path=join(tmp,'K0.jsonl');
        await assert.rejects(summarizeGh51Run({planBytes,runId:header.runId,files:duplicate.files}),/duplicate/i);
        const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-report'],{input:JSON.stringify(duplicate),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
        assert.equal(result.status,1);
        assert.equal(result.stderr.trim(),'invalid-input');
      }
      if(dir===original) for(const value of [true,'1']) {
        const altered=structuredClone(input);
        altered.blocks[0].samples[0].value=value;
        await assert.rejects(writeGh51RawSamples(join(tmp,`invalid-${typeof value}.jsonl`),header,altered.blocks[0].samples));
        const invalid=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-report'],{input:JSON.stringify(altered),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
        assert.equal(invalid.status,1);
        assert.equal(invalid.stderr.trim(),'invalid-input');
      }
      if(dir===original) {
        const swapped=structuredClone(input);
        [swapped.blocks[0],swapped.blocks[1]]=[swapped.blocks[1],swapped.blocks[0]];
        const invalid=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-report'],{input:JSON.stringify(swapped),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
        assert.equal(invalid.status,1);
        assert.equal(invalid.stderr.trim(),'invalid-input');
      }
      if(dir===original) {
        const altered=structuredClone(input);
        altered.blocks[0].evidence.isolationAfter='changed';
        altered.blocks[0].samples[0].value=true;
        await assert.rejects(writeGh51RawSamples(join(tmp,'invalid-blocked.jsonl'),header,altered.blocks[0].samples));
        const invalid=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-report'],{input:JSON.stringify(altered),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
        assert.equal(invalid.status,1);
        assert.equal(invalid.stderr.trim(),'invalid-input');
      }
      if(dir===original) for(const [count,accepted] of [[255,true],[256,false]]) {
        let extra=null; for(let i=0;i<count;i++) extra=[extra];
        const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-report'],{input:JSON.stringify({...input,extra}),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
        assert.equal(result.status,accepted?0:1,result.stderr);
        if(accepted) assert.equal(result.stdout,JSON.stringify(expected)+'\n'); else assert.equal(result.stderr.trim(),'depth-limit');
      }
    }
  } finally { await rm(tmp,{recursive:true,force:true}); }
});

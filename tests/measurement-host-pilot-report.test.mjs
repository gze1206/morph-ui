import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {cp,mkdtemp,readFile,rm,writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {createHash} from 'node:crypto';
import {summarizeGh51Run} from '../tools/gh51-summary.mjs';
import {readGh51RawSamples} from '../tools/phase2-benchmark.mjs';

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
    for(const dir of [original,changed]) {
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
      if(dir===changed) assert.ok(expected.blocks.some(block=>block.reasons.length));
      const input={header,plan,files,blocks};
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-report'],{input:JSON.stringify(input),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
      assert.equal(actual.status,0,actual.stderr);
      assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
      if(dir===original) for(const [count,accepted] of [[255,true],[256,false]]) {
        let extra=null; for(let i=0;i<count;i++) extra=[extra];
        const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-report'],{input:JSON.stringify({...input,extra}),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
        assert.equal(result.status,accepted?0:1,result.stderr);
        if(accepted) assert.equal(result.stdout,JSON.stringify(expected)+'\n'); else assert.equal(result.stderr.trim(),'depth-limit');
      }
    }
  } finally { await rm(tmp,{recursive:true,force:true}); }
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {readFile,mkdtemp,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {readGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {readGh51WarmPilotBlocks} from '../tools/gh51-warm-pilot.mjs';
import {readGh51BlockEvidence} from '../tools/gh51-summary.mjs';
const hash=bytes=>createHash('sha256').update(bytes).digest('hex');
const dll='tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';

// GH-164 AC-1 and AC-6: warm archived blocks remain consumable by existing JS.
test('GH-164 AC-1 warm archived consumer accepts F# raw files',async()=>{
  const dir=await mkdtemp(join(tmpdir(),'morph-warm-consumer-'));
  try {
    for(const [runId,planName] of [['pilot-20261212w','pilot-2026-12-12-warm'],['pilot-20261212w60','pilot-2026-12-12-warm60']]) {
      const planBytes=await readFile(`docs/benchmarks/gh-51/${planName}.json`),planId=hash(planBytes),files=[],copies=[],items=[];
      for(const block of [0,1]) {
        const raw=`docs/benchmarks/gh-51/${runId}/block-${block}.jsonl`,evidence=`${raw}.processes.json`;
        const rawBytes=await readFile(raw),evidenceBytes=await readFile(evidence),rawSha256=hash(rawBytes),evidenceSha256=hash(evidenceBytes);
        const rawData=await readGh51RawSamples(raw,{planId,runId,sha256:rawSha256});
        const copy=join(dir,`${runId}-${block}.jsonl`);
        const write=spawnSync('dotnet',[dll,'jsonl-write',copy],{input:JSON.stringify(rawData),encoding:'utf8',timeout:30000});
        assert.equal(write.status,0,write.stderr);assert.deepEqual(await readFile(copy),rawBytes);
        const processes={path:evidence,sha256:evidenceSha256};
        files.push({path:raw,sha256:rawSha256,processes}); copies.push({path:copy,sha256:rawSha256,processes});
        items.push({raw:copy,evidence,rawSha256,evidenceSha256,planId,runId});
      }
      const reference=await readGh51WarmPilotBlocks({planBytes,runId,files});
      assert.deepEqual(await readGh51WarmPilotBlocks({planBytes,runId,files:copies}),reference);
      assert.deepEqual(await readGh51WarmPilotBlocks({planBytes,runId,files:[...copies].reverse()}),reference);
      await assert.rejects(readGh51WarmPilotBlocks({planBytes,runId,files:[copies[0],copies[0]]}),/Duplicate block file/);
      for(const item of items) {
        const result=spawnSync('dotnet',[dll,'evidence-pair',item.raw,item.evidence],{input:JSON.stringify(item),encoding:'utf8',timeout:30000});
        assert.equal(result.status,0,result.stderr);
        const raw=await readGh51RawSamples(item.raw,{planId,runId,sha256:item.rawSha256});
        const evidence=await readGh51BlockEvidence({path:item.raw,processes:{path:item.evidence,sha256:item.evidenceSha256}},{planId,runId});
        assert.equal(result.stdout,JSON.stringify({raw,evidence})+'\n');
      }
      for(const i of [0,1]) {
        const item={...items[i],evidence:items[1-i].evidence,evidenceSha256:items[1-i].evidenceSha256};
        const swapped=spawnSync('dotnet',[dll,'evidence-pair',item.raw,item.evidence],{input:JSON.stringify(item),encoding:'utf8',timeout:30000});
        assert.equal(swapped.status,1);assert.equal(swapped.stderr.trim(),'invalid-input');
        const rawSwap={...items[i],raw:items[1-i].raw,rawSha256:items[1-i].rawSha256};
        const swappedRaw=spawnSync('dotnet',[dll,'evidence-pair',rawSwap.raw,rawSwap.evidence],{input:JSON.stringify(rawSwap),encoding:'utf8',timeout:30000});
        assert.equal(swappedRaw.status,1);assert.equal(swappedRaw.stderr.trim(),'invalid-input');
      }
      const reordered=Object.fromEntries(Object.entries(items[0]).reverse());
      const orderResult=spawnSync('dotnet',[dll,'evidence-pair',reordered.raw,reordered.evidence],{input:JSON.stringify(reordered),encoding:'utf8',timeout:30000});
      assert.equal(orderResult.status,0,orderResult.stderr);
      const reorderedRaw=await readGh51RawSamples(reordered.raw,{planId,runId,sha256:reordered.rawSha256});
      const reorderedEvidence=await readGh51BlockEvidence({path:reordered.raw,processes:{path:reordered.evidence,sha256:reordered.evidenceSha256}},{planId,runId});
      assert.equal(orderResult.stdout,JSON.stringify({raw:reorderedRaw,evidence:reorderedEvidence})+'\n');
      for(const value of [null,true,'x',[]]) {
        const item={...items[0],runId:value};
        await assert.rejects(readGh51RawSamples(item.raw,{planId,runId:value,sha256:item.rawSha256}));
        const actual=spawnSync('dotnet',[dll,'evidence-pair',item.raw,item.evidence],{input:JSON.stringify(item),encoding:'utf8',timeout:30000});
        assert.equal(actual.status,1);assert.match(actual.stderr,/^(invalid-input|raw-header-mismatch)\n$/);
      }
      for(const [depth,accepted] of [[255,true],[256,false]]) {
        let extra=null;for(let i=0;i<depth;i++)extra=[extra];
        const item={...items[0],extra};
        const actual=spawnSync('dotnet',[dll,'evidence-pair',item.raw,item.evidence],{input:JSON.stringify(item),encoding:'utf8',timeout:30000});
        assert.equal(actual.status,accepted?0:1,actual.stderr);
        if(accepted) {
          const raw=await readGh51RawSamples(item.raw,{planId,runId,sha256:item.rawSha256});
          const evidence=await readGh51BlockEvidence({path:item.raw,processes:{path:item.evidence,sha256:item.evidenceSha256}},{planId,runId});
          assert.equal(actual.stdout,JSON.stringify({raw,evidence})+'\n');
        } else assert.equal(actual.stderr.trim(),'depth-limit');
      }
    }
  } finally {await rm(dir,{recursive:true,force:true});}
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {readFile,mkdtemp,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {readGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {summarizeGh51Run} from '../tools/gh51-summary.mjs';

const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const dll = 'tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';

// GH-164 AC-1 and AC-6: the existing JS consumer reads F#-written archived evidence.
test('GH-164 AC-1 archived pilot consumer accepts F# raw files', async () => {
  const dir=await mkdtemp(join(tmpdir(),'morph-consumer-'));
  try {
    const planBytes=await readFile('docs/benchmarks/gh-51/pilot-2026-12-11.json');
    const runId='pilot-20261211', planId=hash(planBytes), files=[], copies=[];
    for (const block of [0,1]) {
      const path=`docs/benchmarks/gh-51/${runId}/block-${block}.jsonl`;
      const processPath=`${path}.processes.json`;
      const source=await readFile(path), evidence=await readFile(processPath);
      const expected={planId,runId,sha256:hash(source)};
      const raw=await readGh51RawSamples(path,expected);
      const target=join(dir,`block-${block}.jsonl`);
      const written=spawnSync('dotnet',[dll,'jsonl-write',target],{input:JSON.stringify(raw),encoding:'utf8',timeout:30000});
      assert.equal(written.status,0,written.stderr);
      assert.deepEqual(await readFile(target),source);
      assert.deepEqual(await readGh51RawSamples(target,expected),raw);
      const processes={path:processPath,sha256:hash(evidence)};
      files.push({path,sha256:expected.sha256,processes});
      copies.push({path:target,sha256:expected.sha256,processes});
    }
    const original=await summarizeGh51Run({planBytes,runId,files});
    const translated=await summarizeGh51Run({planBytes,runId,files:copies});
    assert.deepEqual(translated.summaries,original.summaries);
    assert.deepEqual(translated.blocks.map(({path,...block})=>block),original.blocks.map(({path,...block})=>block));
    const reversed=await summarizeGh51Run({planBytes,runId,files:[...copies].reverse()});
    assert.deepEqual(reversed.summaries,translated.summaries);
    assert.deepEqual(reversed.blocks,translated.blocks);
    const swapped=[{...copies[0],processes:copies[1].processes}, {...copies[1],processes:copies[0].processes}];
    await assert.rejects(summarizeGh51Run({planBytes,runId,files:swapped}),/another block/);
    await assert.rejects(summarizeGh51Run({planBytes,runId,files:[copies[0],copies[0]]}),/Duplicate raw file/);
  } finally { await rm(dir,{recursive:true,force:true}); }
});

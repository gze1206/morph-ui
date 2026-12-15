import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {readFile} from 'node:fs/promises';
import {readGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {readGh51BlockEvidence} from '../tools/gh51-summary.mjs';
const hash=b=>createHash('sha256').update(b).digest('hex');

// GH-164 AC-2: compare paired raw and process files with actual JS readers.
test('GH-164 AC-2 evidence pair matches JS and rejects swapped files',async()=>{
  const root='docs/benchmarks/gh-51/pilot-20261211',files=[];
  for(const i of [0,1]) {
    const raw=`${root}/block-${i}.jsonl`,evidence=`${raw}.processes.json`,rawBytes=await readFile(raw),evBytes=await readFile(evidence),meta=JSON.parse(evBytes);
    files.push({raw,evidence,rawSha256:hash(rawBytes),evidenceSha256:hash(evBytes),planId:meta.freeze.planId,runId:meta.runId});
  }
  const cases=[files[0],files[1],
    {...files[0],evidence:files[1].evidence,evidenceSha256:files[1].evidenceSha256},
    {...files[1],evidence:files[0].evidence,evidenceSha256:files[0].evidenceSha256},
    {...files[0],raw:files[1].raw,rawSha256:files[1].rawSha256},
    {...files[1],raw:files[0].raw,rawSha256:files[0].rawSha256},
    ...['planId','runId','rawSha256','evidenceSha256'].flatMap(key=>[null,true,'x',[]].map(value=>({...files[0],[key]:value}))),Object.fromEntries(Object.entries(files[0]).reverse())];
  for(let i=0;i<cases.length;i++) {
    const item=cases[i];let expected=null;
    try {
      const raw=await readGh51RawSamples(item.raw,{sha256:item.rawSha256,planId:item.planId,runId:item.runId});
      const evidence=await readGh51BlockEvidence({path:item.raw,processes:{path:item.evidence,sha256:item.evidenceSha256}},{planId:item.planId,runId:item.runId});
      if(raw.samples.some(sample=>sample.block!==evidence.blockIndex))throw new Error('block mismatch');
      expected=JSON.stringify({raw,evidence})+'\n';
    } catch {}
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','evidence-pair',item.raw,item.evidence],{input:JSON.stringify(item),encoding:'utf8',timeout:30000});
    if(i<2||i===cases.length-1)assert.equal(actual.status,0,`${i}: ${actual.stderr}`);
    if(i>=2&&i<6){assert.equal(expected,null,`${i}`);assert.equal(actual.status,1,`${i}`);assert.equal(actual.stderr.trim(),'invalid-input');}
    if(actual.status===0){assert.notEqual(expected,null,`${i}`);assert.equal(actual.stdout,expected,`${i}`);}else{assert.equal(actual.status,1,`${i}`);assert.match(actual.stderr,/^(invalid-input|raw-hash-mismatch|raw-header-mismatch)\n$/,`${i}`);}
  }
  for(const [depth,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<depth;i++)extra=[extra];
    const item={...files[0],extra};
    const raw=await readGh51RawSamples(item.raw,{sha256:item.rawSha256,planId:item.planId,runId:item.runId});
    const evidence=await readGh51BlockEvidence({path:item.raw,processes:{path:item.evidence,sha256:item.evidenceSha256}},{planId:item.planId,runId:item.runId});
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','evidence-pair',item.raw,item.evidence],{input:JSON.stringify(item),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted)assert.equal(actual.stdout,JSON.stringify({raw,evidence})+'\n');else assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

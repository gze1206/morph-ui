import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {summarizeGh51WarmPilot,gh51WarmPilotRules} from '../tools/gh51-warm-pilot.mjs';
import {summarizeGh51Run} from '../tools/gh51-summary.mjs';
import {readGh51RawSamples,writeGh51RawSamples,gh51BlockOrder} from '../tools/phase2-benchmark.mjs';
import {readFile,writeFile,mkdtemp,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
const hash=value=>createHash('sha256').update(value).digest('hex');

test('GH-194 stdin rejects JSON exceeding 16 MiB',()=>{
  const input='null'+' '.repeat(16*1024*1024-3);
  const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','stringify'],{input,encoding:'utf8',timeout:30000,maxBuffer:32*1024*1024});
  assert.equal(actual.status,1);
  assert.equal(actual.stderr.trim(),'invalid-input');
});

test('GH-194 short-key working set survives 100 blocks and 200 guards',()=>{
 for(const [blockCount,keyCount] of [[40,250],[40,1000],[100,250],[100,1000]]) {
  const names=Array.from({length:keyCount},(_,i)=>`${String(i).padStart(3,'0')}${'x'.repeat(15)}`);
  const values=Object.fromEntries(names.map((name,i)=>[name,i+1]));
  const rules={...gh51WarmPilotRules,primary:names[0],guards:names.slice(1,201).map(metric=>({metric,statistic:'p50'})),warmupPolicy:1,tailIterations:1};
  const plan={groups:['off'],warmup:1,rules,summary:{attempts:blockCount,comparisons:[]}};
  const blocks=Array.from({length:blockCount},(_,block)=>({block,problems:[],outputs:{off:{warmup:1,warmupTrace:[values],metrics:values}}}));
  const input=JSON.stringify({plan,blocks}),summary=summarizeGh51WarmPilot({plan,blocks});
  for(const [operation,expected] of [['warm-settle',{iterations:summary.iterations,settle:summary.settle,warmup:summary.candidates.warmup}],['warm-report',summary],['warm-block-status',summary.blockStatus]]) {
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll',operation],{input,encoding:'utf8',timeout:30000,maxBuffer:32*1024*1024});
    assert.equal(actual.status,0,`${operation}: ${actual.error?.code??''} ${actual.stderr}`);
    assert.equal(hash(actual.stdout),hash(JSON.stringify(expected)+'\n'));
  }
 }
});

// GH-194: repeated metric scans across more than 32 objects retain JS output.
test('GH-194 large warm working sets match JS within the limit',()=>{
  for(const [count,suffix] of [[125,490],[250,490],[250,0]]) {
    const names=Array.from({length:count},(_,i)=>`${String(i).padStart(3,'0')}${'x'.repeat(suffix)}`);
    const values=Object.fromEntries(names.map((name,i)=>[name,i+1]));
    const rules={...gh51WarmPilotRules,primary:names[0],guards:names.slice(1,41).map(metric=>({metric,statistic:'p50'})),warmupPolicy:1,tailIterations:1};
    const plan={groups:['off'],warmup:1,rules,summary:{attempts:40,comparisons:[]}};
    const blocks=Array.from({length:40},(_,block)=>({block,problems:[],outputs:{off:{warmup:1,warmupTrace:[values],metrics:values}}}));
    const input=JSON.stringify({plan,blocks}),summary=summarizeGh51WarmPilot({plan,blocks});
    if(suffix)assert.ok(Buffer.byteLength(input)>4_000_000);
    else assert.ok(80*count*(96+names[0].length*2)>1024*1024+4*Buffer.byteLength(input),'short-key working set exceeds estimated cache budget');
    for(const [operation,expected] of [['warm-block-status',summary.blockStatus],['warm-settle',{iterations:summary.iterations,settle:summary.settle,warmup:summary.candidates.warmup}],['warm-report',summary]]) {
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll',operation],{input,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024});
      assert.equal(actual.status,0,`${operation}/${count}: ${actual.error?.code??''} ${actual.stderr}`);
      assert.equal(hash(actual.stdout),hash(JSON.stringify(expected)+'\n'),`${operation}/${count}`);
    }
  }
});

test('GH-194 large pilot evidence working sets match JS within the limit',async()=>{
  const tmp=await mkdtemp(join(tmpdir(),'morph-pilot-scale-'));
  try {
    const root='docs/benchmarks/gh-51/pilot-20261211';
    const plan=JSON.parse(await readFile('docs/benchmarks/gh-51/pilot-2026-12-11.json'));
    plan.summary.attempts=40;
    const planBytes=Buffer.from(JSON.stringify(plan)),planId=hash(planBytes),runId='pilot-scale';
    const originalBytes=await readFile(`${root}/block-0.jsonl`),originalHeader=JSON.parse(originalBytes.toString('utf8').split('\n')[0]);
    const source=await readGh51RawSamples(`${root}/block-0.jsonl`,{planId:originalHeader.planId,runId:originalHeader.runId,sha256:hash(originalBytes)});
    const template=JSON.parse(await readFile(`${root}/block-0.jsonl.processes.json`));
    for(const count of [125,250]) {
      const extra=Object.fromEntries(Array.from({length:count},(_,i)=>[`${String(i).padStart(3,'0')}${'x'.repeat(490)}`,i]));
      const files=[],blocks=[],header={planId,runId};
      for(let block=0;block<40;block++) {
        const raw=join(tmp,`${count}-${block}.jsonl`),evidencePath=`${raw}.processes.json`;
        const order=gh51BlockOrder(plan.groups,block),samples=source.samples.map(row=>({...row,block,order,position:order.indexOf(row.group)}));
        await writeGh51RawSamples(raw,header,samples);
        const evidence={...template,blockIndex:block,runId,freeze:{...template.freeze,planId},start:{...template.start,planId},extraA:extra,extraB:extra};
        const evidenceBytes=Buffer.from(JSON.stringify(evidence));await writeFile(evidencePath,evidenceBytes);
        files.push({path:raw,sha256:hash(await readFile(raw)),processes:{path:evidencePath,sha256:hash(evidenceBytes)}});
        blocks.push({evidence,samples});
      }
      const input=JSON.stringify({header,plan,files,blocks});assert.ok(Buffer.byteLength(input)>4_000_000);
      const expected=await summarizeGh51Run({planBytes,runId,files});
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-report'],{input,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024});
      assert.equal(actual.status,0,`pilot-report/${count}: ${actual.error?.code??''} ${actual.stderr}`);
      assert.equal(hash(actual.stdout),hash(JSON.stringify(expected)+'\n'));
    }
  } finally {await rm(tmp,{recursive:true,force:true});}
});

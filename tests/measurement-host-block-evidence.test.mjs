import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {mkdtemp,readFile,writeFile,rm} from 'node:fs/promises';
import {join} from 'node:path';
import {tmpdir} from 'node:os';
import {readGh51BlockEvidence} from '../tools/gh51-summary.mjs';
const hash=bytes=>createHash('sha256').update(bytes).digest('hex');

// GH-164 AC-2: compare process-evidence verification with the actual JS consumer.
test('GH-164 AC-2 block evidence checks archived bytes and mutations',async()=>{
  const dir=await mkdtemp(join(tmpdir(),'morph-evidence-'));
  try {
    const archived=await readFile('docs/benchmarks/gh-51/pilot-20261211/block-0.jsonl.processes.json');
    const original=JSON.parse(archived),planId=original.freeze.planId,runId=original.runId;
    const variants=[archived,...[null,true,'0',1.5,9007199254740992].map(blockIndex=>Buffer.from(JSON.stringify({...original,blockIndex}))),Buffer.from(JSON.stringify({...original,freeze:original.start,start:{...original.freeze,planId:'0'.repeat(64)}}))];
    for(let i=0;i<variants.length;i++) {
      const bytes=variants[i],path=join(dir,`${i}.json`);await writeFile(path,bytes);
      const sha256=hash(bytes);let expected;
      try {expected=JSON.stringify(await readGh51BlockEvidence({path:'block',processes:{path,sha256}},{planId,runId}))+'\n';} catch {expected=null;}
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-evidence'],{input:JSON.stringify({evidenceBase64:bytes.toString('base64'),sha256,planId,runId}),encoding:'utf8',timeout:30000});
      assert.equal(actual.status,expected===null?1:0,`${i}: ${actual.stderr}`);
      if(expected===null)assert.equal(actual.stderr.trim(),'invalid-input');else assert.equal(actual.stdout,expected);
    }
  } finally {await rm(dir,{recursive:true,force:true});}
});

test('GH-164 AC-2 evidence matches JS across identity and stdout mutations',async()=>{
  const dir=await mkdtemp(join(tmpdir(),'morph-evidence-variants-'));
  try {
    const original=JSON.parse(await readFile('docs/benchmarks/gh-51/pilot-20261211/block-0.jsonl.processes.json'));
    const planId=original.freeze.planId,runId=original.runId,variants=[];
    for(const name of ['freeze','start','runId']) for(const value of [null,true,false,[]]) variants.push({...original,[name]:value});
    for(const name of ['freeze','start']) for(const value of [null,true,[],runId]) variants.push({...original,[name]:{...original[name],planId:value}});
    variants.push({...original,runId:planId});
    variants.push(Object.fromEntries(Object.entries(original).reverse()));
    let deep=null;for(let i=0;i<300;i++)deep=[deep];
    for(const value of ['eyJ4IjoxfQ','-_8=',[123,34,120,34,58,49,125],Buffer.from(JSON.stringify(deep)).toString('base64')]) {
      const records=structuredClone(original.processRecords); records[0].stdoutBase64=value;
      variants.push({...original,processRecords:records});
    }
    for(let i=0;i<variants.length;i++) {
      const bytes=Buffer.from(JSON.stringify(variants[i])),path=join(dir,`${i}.json`),sha256=hash(bytes);await writeFile(path,bytes);
      let expected;try {expected=JSON.stringify(await readGh51BlockEvidence({path:'block',processes:{path,sha256}},{planId,runId}))+'\n';}catch{expected=null;}
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-evidence'],{input:JSON.stringify({evidenceBase64:bytes.toString('base64'),sha256,planId,runId}),encoding:'utf8',timeout:30000});
      if(actual.status===0) {assert.notEqual(expected,null,`${i}`);assert.equal(actual.stdout,expected,`${i}`);}
      else {assert.equal(actual.status,1,`${i}: ${actual.stderr}`);assert.match(actual.stderr,/^(invalid-input|depth-limit)\n$/,`${i}`);}
    }
  } finally {await rm(dir,{recursive:true,force:true});}
});

test('GH-164 AC-2 evidence rejects mismatched hashes and excessive depth',async()=>{
  const original=JSON.parse(await readFile('docs/benchmarks/gh-51/pilot-20261211/block-0.jsonl.processes.json'));
  const planId=original.freeze.planId,runId=original.runId;
  const run=(bytes,sha256)=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-evidence'],{input:JSON.stringify({evidenceBase64:bytes.toString('base64'),sha256,planId,runId}),encoding:'utf8',timeout:30000});
  const bytes=Buffer.from(JSON.stringify(original));
  const wrong=run(bytes,'0'.repeat(64));assert.equal(wrong.status,1);assert.equal(wrong.stderr.trim(),'invalid-input');
  const dir=await mkdtemp(join(tmpdir(),'morph-evidence-depth-'));
  try { for(const [count,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<count;i++)extra=[extra];
    const data=Buffer.from(JSON.stringify({...original,extra}));
    const path=join(dir,`${count}.json`),sha256=hash(data);await writeFile(path,data);
    const reference=await readGh51BlockEvidence({path:'block',processes:{path,sha256}},{planId,runId});
    const actual=run(data,sha256);assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted)assert.equal(actual.stdout,JSON.stringify(reference)+'\n');else assert.equal(actual.stderr.trim(),'depth-limit');
  } } finally { await rm(dir,{recursive:true,force:true}); }
});

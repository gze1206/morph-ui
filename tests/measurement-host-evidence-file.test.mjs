import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {mkdtemp,readFile,writeFile,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {readGh51BlockEvidence} from '../tools/gh51-summary.mjs';
const hash=bytes=>createHash('sha256').update(bytes).digest('hex');

// GH-164 AC-2: compare file-based evidence against the actual JS reader.
test('GH-164 AC-2 block evidence file matches JS and rejects mutations',async()=>{
  const dir=await mkdtemp(join(tmpdir(),'morph-evidence-file-'));
  try {
    const original=JSON.parse(await readFile('docs/benchmarks/gh-51/pilot-20261211/block-0.jsonl.processes.json'));
    const planId=original.freeze.planId,runId=original.runId,variants=[original,Object.fromEntries(Object.entries(original).reverse())];
    for(const key of ['freeze','start','runId']) for(const value of [null,true,'x',[]]) variants.push({...original,[key]:value});
    variants.push({...original,freeze:original.start,start:{...original.freeze,planId:runId}});
    let nested=null;for(let i=0;i<255;i++)nested=[nested];variants.push({...original,extra:nested});
    nested=[nested];variants.push({...original,extra:nested});
    for(let i=0;i<variants.length;i++) {
      const bytes=Buffer.from(JSON.stringify(variants[i])),path=join(dir,`${i}.json`),sha256=hash(bytes); await writeFile(path,bytes);
      let expected;try{expected=JSON.stringify(await readGh51BlockEvidence({path:'block',processes:{path,sha256}},{planId,runId}))+'\n';}catch{expected=null;}
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-evidence-file',path],{input:JSON.stringify({sha256,planId,runId}),encoding:'utf8',timeout:30000});
      if(i<2 || i===variants.length-2) assert.equal(actual.status,0,`${i}: ${actual.stderr}`);
      if(i===variants.length-1) {assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'depth-limit');}
      if(actual.status===0){assert.notEqual(expected,null,`${i}`);assert.equal(actual.stdout,expected,`${i}`);} else {assert.equal(actual.status,1,`${i}`);assert.match(actual.stderr,/^(invalid-input|depth-limit)\n$/,`${i}`);}
    }
    const badHash=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-evidence-file',join(dir,'0.json')],{input:JSON.stringify({sha256:'0'.repeat(64),planId,runId}),encoding:'utf8',timeout:30000});
    assert.equal(badHash.status,1);assert.equal(badHash.stderr.trim(),'invalid-input');
    await assert.rejects(readGh51BlockEvidence({path:'block',processes:{path:join(dir,'0.json'),sha256:'0'.repeat(64)}},{planId,runId}));
    const directory=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-evidence-file',dir],{input:JSON.stringify({sha256:'0'.repeat(64),planId,runId}),encoding:'utf8',timeout:30000});
    assert.equal(directory.status,1);assert.equal(directory.stderr.trim(),'invalid-raw-file');
  } finally {await rm(dir,{recursive:true,force:true});}
});

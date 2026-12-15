import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {mkdtemp,readFile,writeFile,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {readGh51BlockEvidence} from '../tools/gh51-summary.mjs';

const dll=process.env.MEASUREMENT_HOST_TEST_DLL??'tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';
const hash=bytes=>createHash('sha256').update(bytes).digest('hex');

test('GH-194 evidence file surrogate keys and missing identities match JS',async()=>{
  const dir=await mkdtemp(join(tmpdir(),'morph-gh194-provenance-'));
  try {
    const original=JSON.parse(await readFile('docs/benchmarks/gh-51/pilot-20261211/block-0.jsonl.processes.json'));
    const {runId}=original,planId=original.freeze.planId;
    const variants=[];
    for(const key of ['\ud800','\udc00']) for(const location of ['root','freeze','start']) for(const position of ['first','last']) {
      const evidence=structuredClone(original),target=location==='root'?evidence:evidence[location];
      const replacement=position==='first'?{[key]:1,...target}:{...target,[key]:1};
      if(location==='root')variants.push({name:`${JSON.stringify(key)}/${location}/${position}`,raw:JSON.stringify(replacement)});
      else {evidence[location]=replacement;variants.push({name:`${JSON.stringify(key)}/${location}/${position}`,raw:JSON.stringify(evidence)});}
    }
    for(const location of ['root','freeze','start']) {
      const evidence=structuredClone(original);
      if(location==='root')delete evidence.runId;else delete evidence[location].planId;
      variants.push({name:`missing/${location}`,raw:JSON.stringify(evidence)});
    }
    const originalRaw=JSON.stringify(original),run=JSON.stringify(runId);
    variants.push({name:'duplicate-escaped-last-valid',raw:originalRaw.replace(`"runId":${run}`,`"runId":"bad","run\\u0049d":${run}`)});
    variants.push({name:'duplicate-escaped-last-invalid',raw:originalRaw.replace(`"runId":${run}`,`"runId":${run},"run\\u0049d":"bad"`)});
    for(const item of variants.slice(-2))assert.notEqual(item.raw,originalRaw,item.name);
    for(let i=0;i<variants.length;i++) {
      const item=variants[i],bytes=Buffer.from(item.raw),path=join(dir,`${i}.json`),sha256=hash(bytes);
      await writeFile(path,bytes);
      let expected=null;try{expected=JSON.stringify(await readGh51BlockEvidence({path:'block',processes:{path,sha256}},{planId,runId}))+'\n';}catch{}
      const actual=spawnSync('dotnet',[dll,'block-evidence-file',path],{input:JSON.stringify({sha256,planId,runId}),encoding:'utf8',timeout:30000});
      assert.equal(actual.status,expected===null?1:0,`${item.name}: ${actual.stderr}`);
      if(expected===null)assert.equal(actual.stderr.trim(),'invalid-input',item.name);else assert.equal(actual.stdout,expected,item.name);
    }
  } finally {await rm(dir,{recursive:true,force:true});}
});

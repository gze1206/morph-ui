import test from 'node:test';
import assert from 'node:assert/strict';
import {cp,mkdtemp,readFile,rm,writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {summarizeGh51FormalRun} from '../tools/gh51-formal-summary.mjs';
import {readGh51RawSamples,writeGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {createHash} from 'node:crypto';

// GH-190: preserve the actual JS consumer acceptance matrix before its F# port.
test('GH-190 formal attempt state and sample order matrix',async()=>{
  const root='docs/benchmarks/gh-51/formal-20261214a',tmp=await mkdtemp(join(tmpdir(),'morph-matrix-')),dir=join(tmp,'run');
  try {
    await cp(root,dir,{recursive:true});
    const planBytes=await readFile('docs/benchmarks/gh-51/formal-2026-12-14.json'),freeze=JSON.parse(await readFile(`${root}/freeze.json`));
    const path=join(dir,'cold-0.jsonl'),evidencePath=`${path}.processes.json`,rawBytes=await readFile(path),evBytes=await readFile(evidencePath);
    const planId=createHash('sha256').update(planBytes).digest('hex'),runId='formal-20261214a',raw=await readGh51RawSamples(path,{planId,runId,sha256:createHash('sha256').update(rawBytes).digest('hex')});
    const baseline=JSON.parse(evBytes);
    const outcomes={normal:[true,false,false,false,false],interrupted:[true,true,true,false,false],withheld:[true,true,true,false,false],invalidFlag:[false,false,false,false,false],emptyRecords:[false,false,false,false,false]};
    for(const [state,expected] of Object.entries(outcomes)) for(const [index,order] of ['original','reverse','groups','duplicate','missing'].entries()) {
      const evidence=structuredClone(baseline);
      let rows=structuredClone(raw.samples);
      if(state==='interrupted'||state==='withheld') {
        evidence[state]=true;evidence.blockValid=false;evidence.processRecords=[];
        rows=rows.map(row=>({...row,status:state==='interrupted'?'missing':'failed',value:null,reason:state}));
      } else if(state==='invalidFlag')evidence.blockValid=false; else if(state==='emptyRecords')evidence.processRecords=[];
      if(order==='reverse')rows.reverse();
      if(order==='groups'){const n=rows.length/3;rows=[...rows.slice(n,2*n),...rows.slice(0,n),...rows.slice(2*n)];}
      if(order==='duplicate')rows.push(rows[0]);
      if(order==='missing')rows.pop();
      await rm(path,{force:true});await writeGh51RawSamples(path,raw.header,rows);await writeFile(evidencePath,JSON.stringify(evidence)+'\n');
      let accepted=true;try {await summarizeGh51FormalRun({planBytes,freeze,runDir:dir,runRef:root});}catch{accepted=false;}
      assert.equal(accepted,expected[index],`${state}/${order}`);
    }
  } finally {await rm(tmp,{recursive:true,force:true});}
});

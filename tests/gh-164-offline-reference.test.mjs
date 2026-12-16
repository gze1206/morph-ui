import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtempSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {spawnSync} from 'node:child_process';
import {restoreReference} from '../tools/gh164-offline-reference.mjs';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';
import {gh51WarmPilotPlanRules} from '../tools/gh51-warm-pilot.mjs';

test('GH-164 archived JS restores offline and matches live JS and F#', {timeout:120000},async()=>{
 const dest=mkdtempSync(join(tmpdir(),'gh164-reference-'));
 try{
  restoreReference(dest);
  const formal=await import(pathToFileURL(join(dest,'tools/gh51-formal.mjs'))),warm=await import(pathToFileURL(join(dest,'tools/gh51-warm-pilot.mjs')));
  assert.deepEqual(warm.gh51WarmPilotPlanRules(),gh51WarmPilotPlanRules());
  const host=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-rules'],{input:JSON.stringify(warm.gh51WarmPilotPlanRules()),encoding:'utf8',timeout:30000});
  assert.equal(host.status,0,host.stderr);assert.equal(host.stdout,'true\n');
  const plan=JSON.parse(readFileSync(join(dest,'docs/benchmarks/gh-51/formal-2026-12-14.json')));
  for(let attempt=0;attempt<6;attempt++){
   const ev=JSON.parse(readFileSync(join(dest,`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`)));
   const input={plan,series:plan.series[0],attempt,processRecords:ev.processRecords,isolation:ev.isolation,isolationAfter:ev.isolationAfter,fixedAfter:ev.fixedAfter};
   for(const state of ['original','not-run']){
    const value=structuredClone(input);if(state==='not-run')value.processRecords[0].status='not-run';
    const select=x=>({blockValid:x.blockValid,invalidReasons:x.invalidReasons,stop:x.stop});
    const saved=select(formal.classifyGh51FormalAttempt(plan,value.series,attempt,value)),live=select(classifyGh51FormalAttempt(plan,value.series,attempt,value));
    assert.deepEqual(saved,live,`${attempt}/${state}`);
    const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-attempt-validity'],{input:JSON.stringify(value),encoding:'utf8',timeout:30000});
    assert.equal(result.status,0,result.stderr);assert.equal(result.stdout,JSON.stringify(saved)+'\n',`${attempt}/${state}`);
   }
  }
 }finally{rmSync(dest,{recursive:true,force:true});}
});

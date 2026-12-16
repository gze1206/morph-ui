import test from 'node:test';
import assert from 'node:assert/strict';
import {cp,mkdtemp,readFile,readdir,rm,writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {summarizeGh51FormalRun} from '../tools/gh51-formal-summary.mjs';
import {readGh51RawSamples,writeGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {createHash} from 'node:crypto';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

// GH-190: preserve the actual JS consumer acceptance matrix before its F# port.
test('GH-190 formal attempt state and sample order matrix',async()=>{
  const root='docs/benchmarks/gh-51/formal-20261214a',tmp=await mkdtemp(join(tmpdir(),'morph-matrix-')),dir=join(tmp,'run');
  try {
    await cp(root,dir,{recursive:true});
    const planBytes=await readFile('docs/benchmarks/gh-51/formal-2026-12-14.json'),freeze=JSON.parse(await readFile(`${root}/freeze.json`));
    const path=join(dir,'cold-0.jsonl'),evidencePath=`${path}.processes.json`,rawBytes=await readFile(path),evBytes=await readFile(evidencePath);
    const planId=createHash('sha256').update(planBytes).digest('hex'),runId='formal-20261214a',raw=await readGh51RawSamples(path,{planId,runId,sha256:createHash('sha256').update(rawBytes).digest('hex')});
    const baseline=JSON.parse(evBytes);
    const plan=JSON.parse(planBytes),header={planId,runId};
    const initial=await summarizeGh51FormalRun({planBytes,freeze,runDir:dir,runRef:root}),seriesData=[];
    for(const series of plan.series) {
      const attempts=initial.series.find(row=>row.cache===series.cache).attempts,validity=[],samples=[],evidence=[];
      for(let block=0;block<attempts;block++) {
        const file=join(dir,`${series.cache}-${block}.jsonl`),bytes=await readFile(file),record=JSON.parse(await readFile(`${file}.processes.json`));
        validity.push(record.blockValid);evidence.push(record);
        samples.push(...(await readGh51RawSamples(file,{...header,sha256:createHash('sha256').update(bytes).digest('hex')})).samples);
      }
      seriesData.push({series,validity,samples,evidence});
    }
    const base={header,plan,seriesData,context:{start:initial.start,end:initial.end,problems:initial.problems,files:initial.files}};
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
      let report=null;try {report=await summarizeGh51FormalRun({planBytes,freeze,runDir:dir,runRef:root});}catch{}
      const accepted=report!==null;
      assert.equal(accepted,expected[index],`${state}/${order}`);
      const input=structuredClone(base),first=input.seriesData[0];
      first.validity[0]=evidence.blockValid;first.evidence[0]=evidence;
      first.samples=[...rows,...first.samples.slice(raw.samples.length)];
      if(report) input.context={start:report.start,end:report.end,problems:report.problems,files:report.files};
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:JSON.stringify(input),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
      assert.equal(actual.status,accepted?0:1,`${state}/${order}: ${actual.stderr}`);
      if(accepted)assert.equal(actual.stdout,JSON.stringify(report)+'\n',`${state}/${order}`);else assert.equal(actual.stderr.trim(),'invalid-input');
    }
  } finally {await rm(tmp,{recursive:true,force:true});}
});

test('GH-190 formal report independently validates process state across all six orders',async()=>{
  const root='docs/benchmarks/gh-51/formal-20261214a',tmp=await mkdtemp(join(tmpdir(),'morph-state-order-')),dir=join(tmp,'run');
  try{
    await cp(root,dir,{recursive:true});
    for(const name of await readdir(dir)){const match=name.match(/^(cold|warm)-(\d+)\./);if(match&&(match[1]==='warm'||Number(match[2])>=6))await rm(join(dir,name));}
    const planBytes=await readFile('docs/benchmarks/gh-51/formal-2026-12-14.json'),plan=JSON.parse(planBytes),freeze=JSON.parse(await readFile(`${root}/freeze.json`)),runRef=root,runId='formal-20261214a',planId=createHash('sha256').update(planBytes).digest('hex'),header={planId,runId};
    const report=await summarizeGh51FormalRun({planBytes,freeze,runDir:dir,runRef}),seriesData=[];
    for(const series of plan.series){const count=report.series.find(x=>x.cache===series.cache).attempts,validity=[],samples=[],evidence=[];for(let i=0;i<count;i++){const path=join(dir,`${series.cache}-${i}.jsonl`),bytes=await readFile(path),ev=JSON.parse(await readFile(`${path}.processes.json`));validity.push(ev.blockValid);evidence.push(ev);samples.push(...(await readGh51RawSamples(path,{...header,sha256:createHash('sha256').update(bytes).digest('hex')})).samples);}seriesData.push({series,validity,samples,evidence});}
    const base={header,plan,seriesData,context:{start:report.start,end:report.end,problems:report.problems,files:report.files}},perBlock=plan.groups.length*plan.metrics.length;
    for(let attempt=0;attempt<6;attempt++)for(const state of ['ok','not-run','exit-failed','cleanup','not-run-priority','exit-failed-priority','cleanup-priority','invalid-output','wrapper-not-ready','wrapper-error']){
      const path=join(dir,`cold-${attempt}.jsonl`),evPath=`${path}.processes.json`,oldRaw=await readFile(path),oldEv=await readFile(evPath),ev=JSON.parse(oldEv),record=ev.processRecords[attempt%3];
      if(state==='not-run'){record.status='not-run';record.errorCode='stopped';}if(state==='exit-failed')record.status='exit-failed';if(state==='cleanup')record.treeCleanup='unverified';if(state==='invalid-output')record.stdoutBase64=Buffer.from('{invalid').toString('base64');
      if(state.endsWith('-priority')){record.stdoutBase64=Buffer.from('{invalid').toString('base64');record.treeCleanup='unverified';ev.fixedAfter={...ev.fixedAfter,source:'dirty'};if(state==='not-run-priority'){record.status='not-run';record.errorCode='stopped';}if(state==='exit-failed-priority')record.status='exit-failed';}
      if(state==='wrapper-not-ready'){const data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));data.hostFocus.backward='wrong';record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
      if(state==='wrapper-error'){const baseline=ev.processRecords.find(x=>x.group==='pass-off'),data=JSON.parse(Buffer.from(baseline.stdoutBase64,'base64').toString('utf8'));data.logical.initial=[{visible:true}];data.logical.hidden=[null];baseline.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
      const computed=classifyGh51FormalAttempt(plan,plan.series[0],attempt,ev);Object.assign(ev,{blockValid:computed.blockValid,invalidReasons:computed.invalidReasons,collectors:computed.collectors,readiness:computed.readiness,stop:computed.stop});
      if(state.endsWith('-priority'))assert.equal(computed.stop,'process cleanup not confirmed',`${attempt}/${state}`);
      const raw=await readGh51RawSamples(path,{...header,sha256:createHash('sha256').update(oldRaw).digest('hex')});await rm(path);await writeGh51RawSamples(path,raw.header,computed.samples);await writeFile(evPath,JSON.stringify(ev)+'\n');
      const expected=await summarizeGh51FormalRun({planBytes,freeze,runDir:dir,runRef}),input=structuredClone(base),row=input.seriesData[0];row.validity[attempt]=ev.blockValid;row.evidence[attempt]=ev;row.samples.splice(attempt*perBlock,perBlock,...computed.samples);input.context={start:expected.start,end:expected.end,problems:expected.problems,files:expected.files};
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:JSON.stringify(input),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024}),label=`${attempt}/${state}`;
      if(state==='invalid-output'||state==='wrapper-error'){if(state==='wrapper-error')assert.equal(computed.readiness.status,'error',label);assert.equal(actual.status,1,label);assert.equal(actual.stderr.trim(),'invalid-input',label);}else{assert.equal(actual.status,0,`${label}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n',label);}
      if(state==='wrapper-not-ready'){assert.equal(computed.blockValid,true,label);assert.equal(computed.readiness.ready,false,label);const forged=structuredClone(input);forged.context.problems=forged.context.problems.filter(x=>!x.startsWith('valid attempts not ready for measurement: '));const rejected=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:JSON.stringify(forged),encoding:'utf8',timeout:60000});assert.equal(rejected.status,1,label);assert.equal(rejected.stderr.trim(),'invalid-input');const reordered=structuredClone(input),last=reordered.context.problems.pop();reordered.context.problems.unshift(last);const rejectedOrder=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:JSON.stringify(reordered),encoding:'utf8',timeout:60000});assert.equal(rejectedOrder.status,1,label);assert.equal(rejectedOrder.stderr.trim(),'invalid-input');}
      await writeFile(path,oldRaw);await writeFile(evPath,oldEv);
    }
  }finally{await rm(tmp,{recursive:true,force:true});}
});

test('GH-190 formal report independently validates non-wrapper readiness',async()=>{
  const root='docs/benchmarks/gh-51/formal-20261214a',tmp=await mkdtemp(join(tmpdir(),'morph-non-wrapper-')),dir=join(tmp,'run');
  try{
    await cp(root,dir,{recursive:true});for(const name of await readdir(dir)){const match=name.match(/^(cold|warm)-(\d+)\./);if(match&&(match[1]==='warm'||Number(match[2])>=2))await rm(join(dir,name));}
    const originalPlan=await readFile('docs/benchmarks/gh-51/formal-2026-12-14.json'),plan=JSON.parse(originalPlan);plan.target.workload='hud';for(const comparison of plan.comparisons)comparison.primary.workload='hud';
    const planBytes=Buffer.from(JSON.stringify(plan)),planId=createHash('sha256').update(planBytes).digest('hex'),runId='formal-20261214a',header={planId,runId},oldHeader={planId:createHash('sha256').update(originalPlan).digest('hex'),runId};
    const runPath=join(dir,'run.json'),run=JSON.parse(await readFile(runPath));run.start.planId=planId;run.registration={authenticated:false};await writeFile(runPath,JSON.stringify(run)+'\n');
    const evidence=[],validity=[],samples=[];
    for(let attempt=0;attempt<2;attempt++){
      const path=join(dir,`cold-${attempt}.jsonl`),evPath=`${path}.processes.json`,bytes=await readFile(path),raw=await readGh51RawSamples(path,{...oldHeader,sha256:createHash('sha256').update(bytes).digest('hex')}),ev=JSON.parse(await readFile(evPath));
      for(const record of ev.processRecords){const data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));data.workload='hud';data.measurementReady=attempt===1;data.unverified=attempt===1?[]:['b','a'];record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
      const result=classifyGh51FormalAttempt(plan,plan.series[0],attempt,ev);Object.assign(ev,{blockValid:result.blockValid,invalidReasons:result.invalidReasons,collectors:result.collectors,readiness:result.readiness,stop:result.stop});
      await rm(path);await writeGh51RawSamples(path,{...raw.header,planId},result.samples);await writeFile(evPath,JSON.stringify(ev)+'\n');evidence.push(ev);validity.push(ev.blockValid);samples.push(...result.samples);
    }
    const expected=await summarizeGh51FormalRun({planBytes,freeze:JSON.parse(await readFile(`${root}/freeze.json`)),runDir:dir,runRef:root}),seriesData=plan.series.map((series,i)=>i===0?{series,evidence,validity,samples}:{series,evidence:[],validity:[],samples:[]}),input={header,plan,seriesData,context:{start:expected.start,end:expected.end,problems:expected.problems,files:expected.files}};
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:JSON.stringify(input),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');assert.ok(expected.problems.some(x=>x.startsWith('valid attempts not ready for measurement: collectors defer')));
    const forged=structuredClone(input);forged.context.problems=forged.context.problems.filter(x=>!x.startsWith('valid attempts not ready for measurement: '));const rejected=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:JSON.stringify(forged),encoding:'utf8',timeout:60000});assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
  }finally{await rm(tmp,{recursive:true,force:true});}
});

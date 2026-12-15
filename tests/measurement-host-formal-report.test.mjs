import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {cp,mkdtemp,readFile,readdir,rm,writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {createHash} from 'node:crypto';
import {summarizeGh51FormalRun} from '../tools/gh51-formal-summary.mjs';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';
import {readGh51RawSamples,writeGh51RawSamples,gh51BlockProgress,gh51PairedSummary} from '../tools/phase2-benchmark.mjs';
import {nearLimit} from './measurement-host-large-input.mjs';

// GH-164 AC-6: assemble preverified formal evidence into the actual JS report bytes.
test('GH-164 AC-6 assembles archived formal reports with JS', async () => {
  const temp=await mkdtemp(join(tmpdir(),'morph-formal-coercion-'));
  try {
  const changedDir=join(temp,'formal-20261212a');
  await cp('docs/benchmarks/gh-51/formal-20261212a',changedDir,{recursive:true});
  const changedPlanBytes=await readFile('docs/benchmarks/gh-51/formal-2026-12-12.json');
  const changedPlan=JSON.parse(changedPlanBytes);
  const changedHeader={planId:createHash('sha256').update(changedPlanBytes).digest('hex'),runId:'formal-20261212a'};
  for(const [block,metric,value] of [[0,'read-ms',null],[1,'parse-ms',true],[2,'read-ms','0.2']]) {
    const path=join(changedDir,`cold-${block}.jsonl.processes.json`);
    const evidence=JSON.parse(await readFile(path,'utf8'));
    const record=evidence.processRecords.find(item=>item.group==='pass-on');
    const output=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
    output.metrics[metric]=value;
    record.stdoutBase64=Buffer.from(JSON.stringify(output)).toString('base64');
    const result=classifyGh51FormalAttempt(changedPlan,changedPlan.series[0],block,{processRecords:evidence.processRecords,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
    assert.equal(result.blockValid,true,`${metric}=${value} must reach side-cost aggregation`);
    Object.assign(evidence,{blockValid:result.blockValid,invalidReasons:result.invalidReasons,collectors:result.collectors,readiness:result.readiness,stop:result.stop});
    const rawPath=join(changedDir,`cold-${block}.jsonl`);
    await rm(rawPath);
    await writeGh51RawSamples(rawPath,changedHeader,result.samples);
    await writeFile(path,JSON.stringify(evidence)+'\n');
  }
  const notStartedDir=join(temp,'formal-not-started');
  await cp('docs/benchmarks/gh-51/formal-20261212a',notStartedDir,{recursive:true});
  for(const file of await readdir(notStartedDir)) if(file.startsWith('warm-')) await rm(join(notStartedDir,file));
  let baselineSideCount;
  for(const [date,run,dir,changed] of [
    ['2026-12-12','formal-20261212a','docs/benchmarks/gh-51/formal-20261212a',false],
    ['2026-12-14','formal-20261214a','docs/benchmarks/gh-51/formal-20261214a',false],
    ['2026-12-12','formal-20261212a',changedDir,true],
    ['2026-12-12','formal-20261212a',notStartedDir,'not-started'],
  ]) {
    const planBytes=await readFile(`docs/benchmarks/gh-51/formal-${date}.json`);
    const plan=JSON.parse(planBytes);
    const freeze=JSON.parse(await readFile(`${dir}/freeze.json`,'utf8'));
    const report=await summarizeGh51FormalRun({planBytes,freeze,runDir:dir,runRef:`docs/benchmarks/gh-51/${run}`});
    const side=report.comparisons.find(row=>row.series==='cold' && row.candidate==='pass-on').sideCost;
    if(run==='formal-20261212a' && !changed) { baselineSideCount=side.stats.n; assert.equal(baselineSideCount,30); }
    if(changed===true) assert.equal(side.stats.n,baselineSideCount-3);
    if(changed==='not-started') {
      assert.equal(report.series.find(row=>row.cache==='warm').status,'not-started');
      assert.equal(report.comparisons.some(row=>row.series==='warm'),false);
    }
    const header={planId:createHash('sha256').update(planBytes).digest('hex'),runId:report.runId};
    const seriesData=[];
    for(const series of plan.series) {
      const row=report.series.find(item=>item.cache===series.cache);
      const validity=[],samples=[],evidence=[];
      for(let block=0;block<row.attempts;block++) {
        const path=`${dir}/${series.cache}-${block}.jsonl`;
        const bytes=await readFile(path);
        const record=JSON.parse(await readFile(`${path}.processes.json`,'utf8'));
        validity.push(record.blockValid);
        evidence.push({processRecords:record.processRecords});
        samples.push(...(await readGh51RawSamples(path,{...header,sha256:createHash('sha256').update(bytes).digest('hex')})).samples);
      }
      seriesData.push({series,validity,samples,evidence});
    }
    const context={start:report.start,end:report.end,problems:report.problems,files:report.files};
    const input={header,plan,seriesData,context};
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:JSON.stringify(input),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
    assert.equal(actual.status,0,actual.stderr);
    assert.equal(actual.stdout,JSON.stringify(report)+'\n',run);
    if(run==='formal-20261212a' && !changed) {
      // GH-194: a large, otherwise ignored envelope still produces the JS report.
      const fields=Object.fromEntries(Array.from({length:1000},(_,i)=>[`${String(i).padStart(3,'0')}${'x'.repeat(15)}`,i]));
      const large=JSON.stringify({...input,extra:Array.from({length:100},()=>fields)});
      const started=performance.now();
      const largeResult=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:large,encoding:'utf8',timeout:30000,maxBuffer:32*1024*1024});
      assert.equal(largeResult.status,0,largeResult.stderr);
      assert.equal(largeResult.stdout,JSON.stringify(report)+'\n');
      console.log(`formal-report bytes=${Buffer.byteLength(large)} elapsed_ms=${Math.round(performance.now()-started)}`);
      for(const shape of ['object-string','empty-objects','arrays']) {
        const deep=nearLimit(input,shape),deepStarted=performance.now();
        const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:deep,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024});
        assert.equal(result.status,0,`${shape}: ${result.error?.code??''} ${result.stderr}`);
        assert.equal(result.stdout,JSON.stringify(report)+'\n');
        console.log(`formal-report shape=${shape} bytes=${Buffer.byteLength(deep)} elapsed_ms=${Math.round(performance.now()-deepStarted)}`);
      }
      // GH-164 AC-6: accepted JS collector outputs outside this host's range must fail explicitly.
      const original=JSON.parse(await readFile(`${dir}/cold-0.jsonl.processes.json`,'utf8'));
      const rejectionResults=[];
      for(const mode of ['deep-stdout','byte-array','unpadded','url-safe']) {
        const altered=structuredClone(input);
        const record=altered.seriesData[0].evidence[0].processRecords.find(item=>item.group==='pass-on');
        const output=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
        if(mode==='deep-stdout') { let extra=null; for(let i=0;i<257;i++) extra=[extra]; output.extra=extra; }
        let bytes=Buffer.from(JSON.stringify(output));
        if(mode==='unpadded' || mode==='url-safe') {
          for(let i=0;i<20 && (!/[-_]/.test(bytes.toString('base64url')) || bytes.length%3===0);i++) { output.extra='ÿ'.repeat(i+1); bytes=Buffer.from(JSON.stringify(output)); }
          assert.match(bytes.toString('base64url'),/[-_]/);
          assert.notEqual(bytes.length%3,0);
        }
        const standard=bytes.toString('base64');
        const url=bytes.toString('base64url');
        record.stdoutBase64=mode==='byte-array'?[...bytes]:mode==='unpadded'?standard.replace(/=+$/,''):mode==='url-safe'?url+'='.repeat((4-url.length%4)%4):standard;
        const evidence=structuredClone(original);
        evidence.processRecords.find(item=>item.group==='pass-on').stdoutBase64=record.stdoutBase64;
        const judged=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:evidence.processRecords,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
        assert.equal(judged.blockValid,true,`${mode} is accepted by JS`);
        const rejected=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:JSON.stringify(altered),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
        rejectionResults.push([mode,rejected.status,rejected.stderr.trim()]);
      }
      assert.deepEqual(rejectionResults,['deep-stdout','byte-array','unpadded','url-safe'].map(mode=>[mode,1,'invalid-input']));
      for(const [count,accepted] of [[255,true],[256,false]]) {
        let extra=null; for(let i=0;i<count;i++) extra=[extra];
        const edge=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:JSON.stringify({...input,extra}),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
        assert.equal(edge.status,accepted?0:1,edge.stderr);
        if(accepted) assert.equal(edge.stdout,JSON.stringify(report)+'\n');
        else assert.equal(edge.stderr.trim(),'depth-limit');
      }
      for(const value of [null,1,'true']) {
        const changed=structuredClone(input);
        const item=changed.seriesData[0];
        item.validity[0]=value;
        assert.throws(()=>gh51BlockProgress(item.series,item.validity));
        const invalid=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:JSON.stringify(changed),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
        assert.equal(invalid.status,1);
        assert.equal(invalid.stderr.trim(),'invalid-input');
      }
      const comparison=plan.comparisons[0], current=seriesData[0];
      const scope={...plan.target,cache:current.series.cache,metric:comparison.primary.metric,unit:comparison.primary.unit};
      for(const value of [null,true,'1']) {
        const changed=structuredClone(input);
        const item=changed.seriesData[0];
        const sample=item.samples.find(row=>row.status==='ok' && row.metric===comparison.primary.metric);
        sample.value=value;
        const config={groups:plan.groups,baseline:comparison.baseline,candidate:comparison.candidate,direction:comparison.primary.direction,attempts:item.validity.length,scope};
        assert.throws(()=>gh51PairedSummary(header,config,item.samples.filter(row=>row.metric===comparison.primary.metric)));
        const invalid=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-report'],{input:JSON.stringify(changed),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
        assert.equal(invalid.status,1);
        assert.equal(invalid.stderr.trim(),'invalid-input');
      }
    }
  }
  } finally { await rm(temp,{recursive:true,force:true}); }
});

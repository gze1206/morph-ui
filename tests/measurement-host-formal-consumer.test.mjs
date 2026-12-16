import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {readFile,mkdtemp,rm,cp,writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {readGh51RawSamples,writeGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {summarizeGh51FormalRun} from '../tools/gh51-formal-summary.mjs';
const hash=bytes=>createHash('sha256').update(bytes).digest('hex');
const dll='tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';

// GH-164 AC-1 and AC-6: the formal summary consumes F#-written archived raw files.
test('GH-164 AC-1 formal archived consumer accepts F# raw files',async()=>{
  const tmp=await mkdtemp(join(tmpdir(),'morph-formal-consumer-'));
  try {
    const source='docs/benchmarks/gh-51/formal-20261214a',runRef=source,runDir=join(tmp,'run');
    const planBytes=await readFile('docs/benchmarks/gh-51/formal-2026-12-14.json');
    const freeze=JSON.parse(await readFile(`${source}/freeze.json`)),planId=hash(planBytes),runId='formal-20261214a';
    await cp(source,runDir,{recursive:true});
    const expected=await summarizeGh51FormalRun({planBytes,freeze,runDir:source,runRef});
    for(const name of ['cold-0','cold-1']) {
      const input=`${source}/${name}.jsonl`,target=join(runDir,`${name}.jsonl`),bytes=await readFile(input);
      const raw=await readGh51RawSamples(input,{planId,runId,sha256:hash(bytes)});
      await rm(target);
      const write=spawnSync('dotnet',[dll,'jsonl-write',target],{input:JSON.stringify(raw),encoding:'utf8',timeout:30000});
      assert.equal(write.status,0,write.stderr);assert.deepEqual(await readFile(target),bytes);
      assert.deepEqual(await readGh51RawSamples(target,{planId,runId,sha256:hash(bytes)}),raw);
    }
    const report=await summarizeGh51FormalRun({planBytes,freeze,runDir,runRef});
    assert.deepEqual(report,expected);
    const plan=JSON.parse(planBytes),header={planId,runId},seriesData=[];
    for(const series of plan.series) {
      const row=report.series.find(item=>item.cache===series.cache),validity=[],samples=[],evidence=[];
      for(let block=0;block<row.attempts;block++) {
        const path=join(runDir,`${series.cache}-${block}.jsonl`),bytes=await readFile(path);
        const record=JSON.parse(await readFile(`${path}.processes.json`,'utf8'));
        validity.push(record.blockValid);evidence.push(record);
        samples.push(...(await readGh51RawSamples(path,{...header,sha256:hash(bytes)})).samples);
      }
      seriesData.push({series,validity,samples,evidence});
    }
    const context={start:report.start,end:report.end,problems:report.problems,files:report.files};
    const input={header,plan,seriesData,context};
    const runFormal=value=>spawnSync('dotnet',[dll,'formal-report'],{input:JSON.stringify(value),encoding:'utf8',timeout:60000,maxBuffer:32*1024*1024});
    const actual=runFormal(input);
    assert.equal(actual.status,0,actual.stderr);
    assert.equal(actual.stdout,JSON.stringify(report)+'\n');
    const reorderedPath=join(runDir,'cold-0.jsonl.processes.json'),reorderedOriginal=await readFile(reorderedPath),reverseKeys=x=>Array.isArray(x)?x.map(reverseKeys):x&&typeof x==='object'?Object.fromEntries(Object.entries(x).reverse().map(([k,v])=>[k,reverseKeys(v)])):x;
    const reorderedEvidence=reverseKeys(JSON.parse(reorderedOriginal));await writeFile(reorderedPath,JSON.stringify(reorderedEvidence)+'\n');const reorderedReport=await summarizeGh51FormalRun({planBytes,freeze,runDir,runRef}),reorderedInput=structuredClone(input);reorderedInput.seriesData[0].evidence[0]=reorderedEvidence;reorderedInput.context={start:reorderedReport.start,end:reorderedReport.end,problems:reorderedReport.problems,files:reorderedReport.files};const reorderedResult=runFormal(reorderedInput);assert.equal(reorderedResult.status,0,reorderedResult.stderr);assert.equal(reorderedResult.stdout,JSON.stringify(reorderedReport)+'\n');await writeFile(reorderedPath,reorderedOriginal);
    // GH-190: a valid report must not trust edited readiness or collectors.
    const redPath=join(runDir,'cold-0.jsonl.processes.json'),redOriginal=await readFile(redPath);
    for(const field of ['readiness','collectors','invalidReasons','stop','attempt','order','processOutput']) {
      const changed=JSON.parse(redOriginal),candidate=structuredClone(input);
      if(field==='readiness')changed.readiness.status='tampered';
      if(field==='collectors')changed.collectors[0].measurementReady=!changed.collectors[0].measurementReady;
      if(field==='invalidReasons')changed.invalidReasons.push('tampered');if(field==='stop')changed.stop='tampered';if(field==='attempt')changed.attempt=1;if(field==='order')changed.order.reverse();
      if(field==='processOutput'){const record=changed.processRecords[0],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));data.replayPass=false;record.stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');}
      candidate.seriesData[0].evidence[0]=changed;await writeFile(redPath,JSON.stringify(changed)+'\n');
      await assert.rejects(summarizeGh51FormalRun({planBytes,freeze,runDir,runRef}));
      const rejected=runFormal(candidate);assert.equal(rejected.status,1,`${field}: ${rejected.stderr}`);assert.equal(rejected.stderr.trim(),'invalid-input');
      await writeFile(redPath,redOriginal);
    }
    const samplePath=join(runDir,'cold-0.jsonl'),sampleBytes=await readFile(samplePath),sampleRaw=await readGh51RawSamples(samplePath,{...header,sha256:hash(sampleBytes)}),modifiedSamples=structuredClone(sampleRaw.samples);modifiedSamples[0].value+=1;
    await rm(samplePath);await writeGh51RawSamples(samplePath,sampleRaw.header,modifiedSamples);await assert.rejects(summarizeGh51FormalRun({planBytes,freeze,runDir,runRef}));
    const forgedSamples=structuredClone(input);forgedSamples.seriesData[0].samples.splice(0,modifiedSamples.length,...modifiedSamples);const rejectedSamples=runFormal(forgedSamples);assert.equal(rejectedSamples.status,1);assert.equal(rejectedSamples.stderr.trim(),'invalid-input');await writeFile(samplePath,sampleBytes);
    // The JS consumer is the oracle; it is not a gate before F# attempt validation.
    const gateEvidence=join(runDir,'cold-0.jsonl.processes.json'),gateOriginal=await readFile(gateEvidence);
    for(const mode of ['validity','records']) {
      const record=JSON.parse(gateOriginal),candidate=structuredClone(input);
      if(mode==='validity'){record.blockValid=false;candidate.seriesData[0].validity[0]=false;}
      else {record.processRecords=[];candidate.seriesData[0].evidence[0].processRecords=[];}
      await writeFile(gateEvidence,JSON.stringify(record)+'\n');
      const direct=runFormal(candidate);assert.equal(direct.status,1,`${mode}: ${direct.stderr}`);assert.equal(direct.stderr.trim(),'invalid-input');
      await assert.rejects(summarizeGh51FormalRun({planBytes,freeze,runDir,runRef}),undefined,mode);
      await writeFile(gateEvidence,gateOriginal);
    }
    const first=await readFile(join(runDir,'cold-0.jsonl')),second=await readFile(join(runDir,'cold-1.jsonl'));
    for(const mode of ['interrupted','withheld']) {
      const rawPath=join(runDir,'cold-0.jsonl'),evPath=`${rawPath}.processes.json`,savedEvidence=await readFile(evPath);
      const originalRecord=JSON.parse(savedEvidence),record={...originalRecord,blockValid:false,processRecords:[],[mode]:true};
      const originalRaw=await readGh51RawSamples(rawPath,{...header,sha256:hash(first)});
      const rows=originalRaw.samples.map(row=>({...row,status:mode==='interrupted'?'missing':'failed',value:null,reason:mode})).reverse();
      await rm(rawPath);await writeGh51RawSamples(rawPath,originalRaw.header,rows);await writeFile(evPath,JSON.stringify(record)+'\n');
      const jsReport=await summarizeGh51FormalRun({planBytes,freeze,runDir,runRef});
      const modified=structuredClone(input);modified.seriesData[0].validity[0]=false;
      modified.seriesData[0].evidence[0]=record;
      modified.seriesData[0].samples=[...rows,...modified.seriesData[0].samples.slice(rows.length)];
      modified.context={start:jsReport.start,end:jsReport.end,problems:jsReport.problems,files:jsReport.files};
      const result=runFormal(modified);
      assert.equal(result.status,0,`${mode}: ${result.stderr}`);
      assert.equal(result.stdout,JSON.stringify(jsReport)+'\n',mode);
      const duplicate=structuredClone(modified);duplicate.seriesData[0].samples[0]=duplicate.seriesData[0].samples[1];
      const rejected=runFormal(duplicate);assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
      await writeFile(rawPath,first);await writeFile(evPath,savedEvidence);
    }
    for(const mode of ['reverse','duplicate']) {
      const path=join(runDir,'cold-0.jsonl');
      const lines=first.toString('utf8').trimEnd().split('\n'),rows=lines.slice(1);
      const changed=mode==='reverse'?[...rows].reverse():[...rows,rows[0]];
      await writeFile(path,[lines[0],...changed,''].join('\n'));
      let jsReport=null;try {jsReport=await summarizeGh51FormalRun({planBytes,freeze,runDir,runRef});} catch {}
      const altered=structuredClone(input),count=rows.length;
      const samples=altered.seriesData[0].samples;
      const firstSamples=samples.slice(0,count);
      altered.seriesData[0].samples=mode==='reverse'?[...firstSamples.reverse(),...samples.slice(count)]:[...firstSamples,firstSamples[0],...samples.slice(count)];
      const result=runFormal(altered);
      if(jsReport) {assert.equal(result.status,0,result.stderr);assert.equal(result.stdout,JSON.stringify(jsReport)+'\n');}
      else {assert.equal(result.status,1,`${mode}: ${result.stderr}`);assert.equal(result.stderr.trim(),'invalid-input');}
      await writeFile(path,first);
    }
    for(const [name,bytes] of [['cold-0',second],['cold-1',first]]) {
      const path=join(runDir,`${name}.jsonl`),saved=await readFile(path);await writeFile(path,bytes);
      await assert.rejects(summarizeGh51FormalRun({planBytes,freeze,runDir,runRef}));
      const altered=structuredClone(input),samples=altered.seriesData[0].samples;
      const sourceBlock=name==='cold-0'?1:0,targetBlock=name==='cold-0'?0:1;
      const replacement=samples.filter(row=>row.block===sourceBlock);
      altered.seriesData[0].samples=samples.flatMap(row=>row.block===targetBlock?[]:[row]).concat(replacement);
      const rejected=runFormal(altered);assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
      await writeFile(path,saved);
    }
    const evidence0=await readFile(join(runDir,'cold-0.jsonl.processes.json'));
    const evidence1=await readFile(join(runDir,'cold-1.jsonl.processes.json'));
    for(const [name,bytes] of [['cold-0',evidence1],['cold-1',evidence0]]) {
      const path=join(runDir,`${name}.jsonl.processes.json`),saved=await readFile(path);await writeFile(path,bytes);
      await assert.rejects(summarizeGh51FormalRun({planBytes,freeze,runDir,runRef}));await writeFile(path,saved);
    }
    const sourceRaw=await readGh51RawSamples(`${source}/cold-0.jsonl`,{planId,runId,sha256:hash(first)});
    for(const value of [null,true,'0',[]]) {
      const raw={...sourceRaw,samples:sourceRaw.samples.map((sample,i)=>i===0?{...sample,block:value}:sample)};
      await assert.rejects(writeGh51RawSamples(join(tmp,`js-${String(value)}.jsonl`),raw.header,raw.samples));
      const actual=spawnSync('dotnet',[dll,'jsonl-write',join(tmp,`fs-${String(value)}.jsonl`)],{input:JSON.stringify(raw),encoding:'utf8',timeout:30000});
      assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'raw-invalid-sample');
    }
    const reordered={samples:sourceRaw.samples,header:Object.fromEntries(Object.entries(sourceRaw.header).reverse())};
    const target=join(tmp,'reordered.jsonl'),write=spawnSync('dotnet',[dll,'jsonl-write',target],{input:JSON.stringify(reordered),encoding:'utf8',timeout:30000});
    assert.equal(write.status,0,write.stderr);
    const js=join(tmp,'reordered-js.jsonl');await writeGh51RawSamples(js,reordered.header,reordered.samples);
    assert.deepEqual(await readFile(target),await readFile(js));
    for(const [depth,accepted] of [[256,true],[257,false]]) {
      let extra=null;for(let i=0;i<depth;i++)extra=[extra];
      const actual=spawnSync('dotnet',[dll,'stringify'],{input:JSON.stringify(extra),encoding:'utf8',timeout:30000});
      assert.equal(actual.status,accepted?0:1,actual.stderr);
      if(accepted)assert.equal(actual.stdout,JSON.stringify(extra));else assert.equal(actual.stderr.trim(),'depth-limit');
    }
  } finally {await rm(tmp,{recursive:true,force:true});}
});

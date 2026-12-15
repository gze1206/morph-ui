import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

// GH-190: compare collector reasons with the JS attempt classifier.
test('GH-190 collector reasons match JS for archived outputs and mutations',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  for(const block of [0,1]) {
    const evidence=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${block}.jsonl.processes.json`));
    const record=evidence.processRecords[0],base=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
    const variants=[base,Object.fromEntries(Object.entries(base).reverse())];
    for(const field of ['sourceCommit','sourceClean','browser','warmup','replayPass','hasPixels']) for(const value of [null,true,false,'x',[],{},undefined]) {
      const copy=structuredClone(base);if(value===undefined)delete copy[field];else copy[field]=value;variants.push(copy);
    }
    for(const value of [null,true,false,'1',[],{},undefined,-1,0]) {
      const copy=structuredClone(base);if(value===undefined)delete copy.metrics['frame-ms'];else copy.metrics['frame-ms']=value;variants.push(copy);
    }
    for(const data of variants) {
      const records=structuredClone(evidence.processRecords);records[0].stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');
      const result=classifyGh51FormalAttempt(plan,plan.series[0],block,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
      const expected=result.invalidReasons.filter(reason=>reason.startsWith(record.group+': ')).map(reason=>reason.slice(record.group.length+2));
      const input={fixed:plan.fixed,data,warmup:plan.series[0].warmup,metrics:plan.metrics.map(metric=>metric.name)};
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-reasons'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
      assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
    }
  }
});

test('GH-190 collector reasons preserve lone surrogate metric keys',()=>{
  const original=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  const evidence=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const record=evidence.processRecords[0],base=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
  for(const name of ['\ud800','\udc00']) for(const present of [true,false]) {
    const plan=structuredClone(original),data=structuredClone(base);
    plan.metrics.push({name,unit:'ms',direction:'lower-is-better'});
    if(present)data.metrics[name]=1;
    const records=structuredClone(evidence.processRecords);records[0].stdoutBase64=Buffer.from(JSON.stringify(data)).toString('base64');
    const result=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
    const expected=result.invalidReasons.filter(x=>x.startsWith(record.group+': ')).map(x=>x.slice(record.group.length+2));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-reasons'],{input:JSON.stringify({fixed:plan.fixed,data,warmup:plan.series[0].warmup,metrics:plan.metrics.map(x=>x.name)}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,`${JSON.stringify(name)}/${present}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
  }
});

test('GH-190 collector reasons enforce depth boundaries',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  const evidence=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const record=evidence.processRecords[0],data=JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8'));
  const js=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:evidence.processRecords,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
  const expected=js.invalidReasons.filter(x=>x.startsWith(record.group+': ')).map(x=>x.slice(record.group.length+2));
  for(const value of [null,true,'x',[],undefined]) {
    const changed={...data};if(value===undefined)delete changed.metrics;else changed.metrics=value;
    const records=structuredClone(evidence.processRecords);records[0].stdoutBase64=Buffer.from(JSON.stringify(changed)).toString('base64');
    const reference=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
    assert.ok(reference.invalidReasons.includes(`${record.group}: invalid collector output`));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-reasons'],{input:JSON.stringify({fixed:plan.fixed,data:changed,warmup:plan.series[0].warmup,metrics:plan.metrics.map(x=>x.name)}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');
  }
  for(const [depth,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<depth;i++)extra=[extra];
    const input={fixed:plan.fixed,data,warmup:plan.series[0].warmup,metrics:plan.metrics.map(x=>x.name),extra};
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-reasons'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted)assert.equal(actual.stdout,JSON.stringify(expected)+'\n');else assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

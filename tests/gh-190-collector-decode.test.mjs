import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

// GH-190: decode collector output and check target with the actual JS classifier.
test('GH-190 collector output matches JS across field and encoding cases',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  for(const block of [0,1]) {
    const evidence=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${block}.jsonl.processes.json`));
    for(const index of [0,1,2]) {
      const original=evidence.processRecords[index],base=JSON.parse(Buffer.from(original.stdoutBase64,'base64').toString('utf8'));
      const variants=[{raw:JSON.stringify(base),label:'valid'},{raw:JSON.stringify(Object.fromEntries(Object.entries(base).reverse())),label:'property-order'}];
      for(const field of ['group','engine','workload','stage','metrics'])for(const value of [null,true,'x',[],{},undefined]) {
        const data=structuredClone(base);if(value===undefined)delete data[field];else data[field]=value;variants.push({raw:JSON.stringify(data),label:`${field}/${String(value)}`});
      }
      const quoted=JSON.stringify(base.group);
      variants.push({raw:JSON.stringify(base).replace(`"group":${quoted}`,`"group":"wrong","gr\\u006fup":${quoted}`),label:'duplicate-last-valid'});
      variants.push({raw:JSON.stringify(base).replace(`"group":${quoted}`,`"gr\\u006fup":${quoted},"group":"wrong"`),label:'duplicate-last-invalid'});
      variants.push({raw:JSON.stringify({...base,extra:{toString:1,valueOf:null,'Symbol.toPrimitive':[],text:'\ud800'}}),label:'object-and-surrogate'});
      variants.push({raw:JSON.stringify({...base,extra:'__INF__'}).replace('"__INF__"','1e400'),label:'infinite-number'});
      for(const {raw,label} of variants) {
        const records=structuredClone(evidence.processRecords);records[index].stdoutBase64=Buffer.from(raw).toString('base64');
        const result=classifyGh51FormalAttempt(plan,plan.series[0],block,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
        const invalid=result.invalidReasons.includes(`${original.group}: invalid collector output`);
        const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-decode'],{input:JSON.stringify({record:records[index],target:plan.target}),encoding:'utf8',timeout:30000});
        assert.equal(actual.status,invalid?1:0,`${block}/${original.group}/${label}: ${actual.stderr}`);
        if(invalid)assert.equal(actual.stderr.trim(),'invalid-input');else assert.equal(actual.stdout,JSON.stringify(JSON.parse(raw))+'\n',label);
      }
    }
  }
});

test('GH-190 collector output depth and noncanonical base64 boundaries',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  const evidence=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const original=evidence.processRecords[0],base=JSON.parse(Buffer.from(original.stdoutBase64,'base64').toString('utf8'));
  for(const [depth,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<depth;i++)extra=[extra];
    const data={...base,extra},record={...original,stdoutBase64:Buffer.from(JSON.stringify(data)).toString('base64')};
    const records=structuredClone(evidence.processRecords);records[0]=record;
    const js=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
    assert.ok(!js.invalidReasons.includes(`${record.group}: invalid collector output`));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-decode'],{input:JSON.stringify({record,target:plan.target}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted)assert.equal(actual.stdout,JSON.stringify(data)+'\n');else assert.equal(actual.stderr.trim(),'depth-limit');
  }
  let bytes;for(let n=1;n<5;n++){bytes=Buffer.from(JSON.stringify({...base,extra:'ÿ'.repeat(n)}));if(bytes.length%3!==0&&/[-_]/.test(bytes.toString('base64url')))break;}
  assert.notEqual(bytes.length%3,0);assert.match(bytes.toString('base64url'),/[-_]/);
  for(const stdoutBase64 of [bytes.toString('base64').replace(/=+$/,''),bytes.toString('base64url')]) {
    const records=structuredClone(evidence.processRecords);records[0].stdoutBase64=stdoutBase64;
    const js=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
    assert.ok(!js.invalidReasons.includes(`${original.group}: invalid collector output`));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-decode'],{input:JSON.stringify({record:records[0],target:plan.target}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');
  }
  for(const stdoutBase64 of [[...bytes],null,true,{},'!!!!']) {
    const records=structuredClone(evidence.processRecords);records[0].stdoutBase64=stdoutBase64;
    const js=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
    assert.equal(js.invalidReasons.includes(`${original.group}: invalid collector output`),!Array.isArray(stdoutBase64));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-collector-decode'],{input:JSON.stringify({record:records[0],target:plan.target}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

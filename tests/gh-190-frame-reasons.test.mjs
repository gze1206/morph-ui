import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

// GH-190: frame consistency comes from the actual JS attempt classifier.
test('GH-190 frame consistency matches JS across collector states and values',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  for(const block of [0,1]) {
    const evidence=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${block}.jsonl.processes.json`));
    const base=evidence.processRecords.map(record=>JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8')));
    const cases=[{label:'valid',outputs:base}];
    for(const value of [undefined,null,true,false,0,-1,-0,0.5,1e200,'bad','\ud800','\udc00','a'.repeat(64),'A'.repeat(64),[],{},['a'.repeat(64)]]) for(const position of [0,1,2]) {
      const outputs=structuredClone(base);if(value===undefined)delete outputs[position].frameSha256;else outputs[position].frameSha256=value;
      cases.push({label:`${position}/${JSON.stringify(value)}`,outputs});
    }
    for(const position of [0,1,2]) {const outputs=structuredClone(base);outputs[position]=null;cases.push({label:`invalid/${position}`,outputs});}
    for(const frame of ['a'.repeat(64)+'\n','a'.repeat(64)+'\r','a'.repeat(64)+'\r\n','a'.repeat(64)+'\u2028','a'.repeat(64)+'\u2029']) {
      const outputs=structuredClone(base);for(const data of outputs)data.frameSha256=frame;cases.push({label:`all/${JSON.stringify(frame)}`,outputs});
    }
    const seen=new Set();
    for(const {label,outputs} of cases) {
      const records=structuredClone(evidence.processRecords);
      for(let i=0;i<records.length;i++) records[i].stdoutBase64=Buffer.from(JSON.stringify(outputs[i])).toString('base64');
      const reference=classifyGh51FormalAttempt(plan,plan.series[0],block,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
      const expected=reference.invalidReasons.includes('frame differs between groups');
      seen.add(expected);
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-frame-mismatch'],{input:JSON.stringify({outputs}),encoding:'utf8',timeout:30000});
      assert.equal(actual.status,0,`${block}/${label}: ${actual.stderr}`);
      assert.equal(actual.stdout,JSON.stringify(expected)+'\n',`${block}/${label}`);
    }
    assert.deepEqual([...seen].sort(),[false,true]);
  }
});

test('GH-190 duplicate escaped frame keys keep the last value',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  const evidence=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const data=evidence.processRecords.map(record=>JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8')));
  const valid='a'.repeat(64),bad='b'.repeat(64);
  for(const [first,last,expected] of [[bad,valid,false],[valid,bad,true]]) {
    const outputs=structuredClone(data);for(const item of outputs)item.frameSha256=valid;
    const original=JSON.stringify(outputs[0]);
    const row=original.replace(`"frameSha256":"${valid}"`,`"\\ud800":0,"frameSha256":"${first}","frame\\u0053ha256":"${last}"`);
    assert.notEqual(row,original);
    const records=structuredClone(evidence.processRecords);
    records[0].stdoutBase64=Buffer.from(row).toString('base64');
    for(let i=1;i<3;i++)records[i].stdoutBase64=Buffer.from(JSON.stringify(outputs[i])).toString('base64');
    const reference=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
    assert.equal(reference.invalidReasons.includes('frame differs between groups'),expected);
    const input=`{"outputs":[${row},${JSON.stringify(outputs[1])},${JSON.stringify(outputs[2])}]}`;
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-frame-mismatch'],{input,encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
  }
});

test('GH-190 frame consistency rejects unsupported containers and depth',()=>{
  for(const outputs of [null,[],[{},{}],[{},{},{},{}],[{},true,{}],[{},[],{}]]) {
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-frame-mismatch'],{input:JSON.stringify({outputs}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1,JSON.stringify(outputs));assert.equal(actual.stderr.trim(),'invalid-input');
  }
  for(const [depth,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<depth;i++)extra=[extra];
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-frame-mismatch'],{input:JSON.stringify({outputs:[null,{},{}],extra}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted)assert.equal(actual.stdout,'false\n');else assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

test('GH-190 identical non-string frames and process-state permutations match JS',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  const evidence=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const base=evidence.processRecords.map(record=>JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8')));
  const inputFor=records=>({processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
  const values=[null,true,false,0,-0,1e21,1e-7,[],{}, {toString:1},{toString:null},{toString:'x',valueOf:1},{valueOf:null},{valueOf:{}}];
  for(const value of values) {
    const outputs=structuredClone(base);for(const item of outputs)item.frameSha256=structuredClone(value);
    const records=structuredClone(evidence.processRecords);
    for(let i=0;i<3;i++)records[i].stdoutBase64=Buffer.from(JSON.stringify(outputs[i])).toString('base64');
    const reference=classifyGh51FormalAttempt(plan,plan.series[0],0,inputFor(records));
    const expected=reference.invalidReasons.includes('frame differs between groups');
    assert.equal(expected,true,`all/${JSON.stringify(value)} must exercise mismatch`);
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-frame-mismatch'],{input:JSON.stringify({outputs}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,`${JSON.stringify(value)}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
  }
  for(const first of ['valid','not-run','failed']) for(const second of ['valid','not-run','failed']) for(const third of ['valid','not-run','failed']) {
    const states=[first,second,third],records=structuredClone(evidence.processRecords),outputs=structuredClone(base);
    for(let i=0;i<3;i++)if(states[i]!=='valid'){records[i].status=states[i];outputs[i]=null;}
    const reference=classifyGh51FormalAttempt(plan,plan.series[0],0,inputFor(records));
    const expected=reference.invalidReasons.includes('frame differs between groups');
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-frame-mismatch'],{input:JSON.stringify({outputs}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,`${states}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n',states.join('/'));
    if(states.some(x=>x!=='valid'))assert.equal(expected,false,`${states} must skip frame comparison`);
  }
});

test('GH-190 frame comparison accepts exactly 8 MiB and rejects one byte more',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  const evidence=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-20261214a/cold-0.jsonl.processes.json'));
  const outputs=evidence.processRecords.map(record=>JSON.parse(Buffer.from(record.stdoutBase64,'base64').toString('utf8')));
  const reference=classifyGh51FormalAttempt(plan,plan.series[0],0,{processRecords:evidence.processRecords,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
  const expected=reference.invalidReasons.includes('frame differs between groups');
  const json=JSON.stringify({outputs}),limit=8*1024*1024,atLimit=json+' '.repeat(limit-Buffer.byteLength(json));
  const run=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-frame-mismatch'],{input,encoding:'utf8',timeout:30000});
  const accepted=run(atLimit);assert.equal(accepted.status,0,accepted.stderr);assert.equal(accepted.stdout,JSON.stringify(expected)+'\n');
  const rejected=run(atLimit+' ');assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
});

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
    for(const value of [undefined,null,true,false,0,-1,0.5,'bad','a'.repeat(64),'A'.repeat(64),[],{},['a'.repeat(64)]]) for(const position of [0,1,2]) {
      const outputs=structuredClone(base);if(value===undefined)delete outputs[position].frameSha256;else outputs[position].frameSha256=value;
      cases.push({label:`${position}/${JSON.stringify(value)}`,outputs});
    }
    for(const position of [0,1,2]) {const outputs=structuredClone(base);outputs[position]=null;cases.push({label:`invalid/${position}`,outputs});}
    for(const {label,outputs} of cases) {
      const records=structuredClone(evidence.processRecords);
      for(let i=0;i<records.length;i++) records[i].stdoutBase64=Buffer.from(JSON.stringify(outputs[i])).toString('base64');
      const reference=classifyGh51FormalAttempt(plan,plan.series[0],block,{processRecords:records,isolation:evidence.isolation,isolationAfter:evidence.isolationAfter,fixedAfter:evidence.fixedAfter});
      const expected=reference.invalidReasons.includes('frame differs between groups');
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-frame-mismatch'],{input:JSON.stringify({outputs}),encoding:'utf8',timeout:30000});
      assert.equal(actual.status,0,`${block}/${label}: ${actual.stderr}`);
      assert.equal(actual.stdout,JSON.stringify(expected)+'\n',`${block}/${label}`);
    }
  }
});

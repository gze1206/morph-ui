import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {summarizeGh51WarmPilot,gh51WarmPilotRules} from '../tools/gh51-warm-pilot.mjs';
const hash=value=>createHash('sha256').update(value).digest('hex');

// GH-194: repeated metric scans across more than 32 objects retain JS output.
test('GH-194 large warm working sets match JS within the limit',()=>{
  for(const count of [125,250]) {
    const names=Array.from({length:count},(_,i)=>`${String(i).padStart(3,'0')}${'x'.repeat(490)}`);
    const values=Object.fromEntries(names.map((name,i)=>[name,i+1]));
    const rules={...gh51WarmPilotRules,primary:names[0],guards:names.slice(1,41).map(metric=>({metric,statistic:'p50'})),warmupPolicy:1,tailIterations:1};
    const plan={groups:['off'],warmup:1,rules,summary:{attempts:40,comparisons:[]}};
    const blocks=Array.from({length:40},(_,block)=>({block,problems:[],outputs:{off:{warmup:1,warmupTrace:[values],metrics:values}}}));
    const input=JSON.stringify({plan,blocks}),summary=summarizeGh51WarmPilot({plan,blocks});
    assert.ok(Buffer.byteLength(input)>4_000_000);
    for(const [operation,expected] of [['warm-settle',{iterations:summary.iterations,settle:summary.settle,warmup:summary.candidates.warmup}],['warm-report',summary]]) {
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll',operation],{input,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024});
      assert.equal(actual.status,0,`${operation}/${count}: ${actual.error?.code??''} ${actual.stderr}`);
      assert.equal(hash(actual.stdout),hash(JSON.stringify(expected)+'\n'),`${operation}/${count}`);
    }
  }
});

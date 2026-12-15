import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {summarizeGh51WarmPilot,gh51WarmPilotRules} from '../tools/gh51-warm-pilot.mjs';

// GH-164 AC-6: complete warm reports retain the JS schema and output bytes.
test('GH-164 AC-6 compares complete warm reports with JS', () => {
  for(const scenario of ['all','mixed','none','gated','side-missing','side-empty','side-null','side-bool','side-mixed','side-bool-read','side-cap','multi','deep-rules']) {
    const rules={...gh51WarmPilotRules,warmupPolicy:1,guards:[{metric:'prepare-ms',statistic:'p95'}],tailIterations:2};
    if(scenario==='gated') delete rules.warmupPolicy;
    if(scenario==='deep-rules') { let extra=null; for(let i=0;i<70;i++) extra=[extra]; rules.extra=extra; }
    const plan={groups:['off','on'],warmup:3,rules,summary:{attempts:4,comparisons:[{baseline:'off',candidate:'on'}]}};
    if (scenario==='multi') plan.summary.comparisons.push({baseline:'on',candidate:'off'});
    const blocks=[2,0,1].map(block=>{
      const output=offset=>{const metric=i=>({'frame-ms':10+offset+i/10,'prepare-ms':3+offset,'read-ms':0.2,'parse-ms':0.3});return {warmup:3,warmupTrace:[0,1,2].map(metric),metrics:metric(3)}};
      return {block,problems:scenario==='none'||(scenario==='mixed'&&block===1)?['failed']:[],outputs:{off:output(block),on:output(block+1)}};
    });
    if (scenario==='side-missing' || scenario==='side-empty') for (const block of blocks) for (const output of Object.values(block.outputs)) {
      for (const metrics of [...output.warmupTrace,output.metrics]) {
        if (scenario==='side-missing') delete metrics['read-ms'];
        else delete metrics['parse-ms'];
      }
    }
    if (['side-null','side-bool','side-mixed','side-bool-read','side-cap','multi','deep-rules'].includes(scenario)) for (const block of blocks) for (const output of Object.values(block.outputs)) {
      for (const metrics of [...output.warmupTrace,output.metrics]) {
        if (scenario==='side-null') metrics['parse-ms']=null;
        if (scenario==='side-bool') metrics['parse-ms']=true;
        if (scenario==='side-mixed' && block===1) { metrics['read-ms']=null; metrics['parse-ms']=true; }
        if (scenario==='side-bool-read' && block===1) { metrics['read-ms']=true; metrics['parse-ms']=false; }
        if (scenario==='side-cap') { metrics['read-ms']=20; metrics['parse-ms']=1; }
      }
    }
    const summary=summarizeGh51WarmPilot({plan,blocks});
    if (scenario==='side-null') assert.equal(summary.series.cold.sideCost.off.n,3);
    if (scenario==='side-cap') assert.equal(summary.series.cold.sideCost.off.withinCap,false);
    const expected=JSON.stringify(summary)+'\n';
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-report'],{input:JSON.stringify({plan,blocks}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);
    assert.equal(actual.stdout,expected,scenario);
  }
});

// GH-164 AC-6: invalid plans are not emitted as reports.
test('GH-164 AC-6 rejects invalid warm report inputs', () => {
  const rules={...gh51WarmPilotRules,warmupPolicy:1,guards:[]};
  const plan={groups:['off'],warmup:1,rules,summary:{attempts:1,comparisons:[]}};
  for(const input of [{plan,blocks:[]},{plan:{...plan,warmup:4097},blocks:[{block:0,problems:[]}]},{plan:{...plan,rules:{...rules,validTarget:0}},blocks:[{block:0,problems:[]}]},...['attemptMargin','maxAttemptsFloor','sideCostCapMs'].flatMap(name=>[-1,undefined].map(value=>({plan:{...plan,rules:{...rules,[name]:value}},blocks:[{block:0,problems:[]}]})))]) {
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-report'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

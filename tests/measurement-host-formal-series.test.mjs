import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {readFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {summarizeGh51FormalRun} from '../tools/gh51-formal-summary.mjs';
import {gh51BlockProgress,gh51PairedSummary,readGh51RawSamples} from '../tools/phase2-benchmark.mjs';

// GH-164 AC-6: compare the F# projection with the actual JS formal report for archived evidence.
test('GH-164 AC-6 compares formal series with actual archived JS reports', async () => {
  let sawExcluded=false, sawMissing=false, sawSideCost=false;
  for(const [date,run] of [['2026-12-12','formal-20261212a'],['2026-12-14','formal-20261214a']]) {
    const dir=`docs/benchmarks/gh-51/${run}`;
    const planBytes=await readFile(`docs/benchmarks/gh-51/formal-${date}.json`);
    const plan=JSON.parse(planBytes);
    const freeze=JSON.parse(await readFile(`${dir}/freeze.json`,'utf8'));
    const report=await summarizeGh51FormalRun({planBytes,freeze,runDir:dir,runRef:dir});
    const header={planId:createHash('sha256').update(planBytes).digest('hex'),runId:report.runId};
    for(const series of plan.series) {
      const seriesRow=report.series.find(row=>row.cache===series.cache);
      const validity=[],samples=[];
      for(let block=0;block<seriesRow.attempts;block++) {
        const path=`${dir}/${series.cache}-${block}.jsonl`;
        const bytes=await readFile(path);
        const evidence=JSON.parse(await readFile(`${path}.processes.json`,'utf8'));
        validity.push(evidence.blockValid);
        const raw=await readGh51RawSamples(path,{...header,sha256:createHash('sha256').update(bytes).digest('hex')});
        samples.push(...raw.samples);
      }
      sawExcluded ||= samples.some(sample=>sample.status==='excluded' && Number.isFinite(sample.value));
      sawMissing ||= samples.some(sample=>sample.status==='missing');
      const rows=report.comparisons.filter(row=>row.series===series.cache);
      sawSideCost ||= rows.some(row=>Object.hasOwn(row.criteria,'sideCost'));
      // sideCost is assembled after the series loop and is outside formal-series' scope.
      const comparisons=rows.map(({sideCost,...row})=>row);
      const expected={series:seriesRow,comparisons};
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-series'],{input:JSON.stringify({header,plan,series,validity,samples}),encoding:'utf8',timeout:30000,maxBuffer:16*1024*1024});
      assert.equal(actual.status,0,actual.stderr);
      assert.equal(actual.stdout,JSON.stringify(expected)+'\n',`${run}/${series.cache}`);
    }
  }
  assert.equal(sawExcluded,true);
  assert.equal(sawMissing,true);
  assert.equal(sawSideCost,true);
});

// GH-164 AC-6: the assembly never coerces non-boolean validity or non-numeric sample values.
test('GH-164 AC-6 rejects coerced formal series inputs', () => {
  const header={planId:'a'.repeat(64),runId:'formal-1'};
  const target={engine:'threejs',workload:'hud',stage:'display'};
  const plan={target,groups:['off','on'],comparisons:[{baseline:'off',candidate:'on',primary:{metric:'frame-ms',unit:'ms',direction:'lower-is-better'},guardrails:[]}]};
  const series={cache:'cold',validTarget:1,maxAttempts:1};
  for(const value of [null,true,'1']) {
    const scope={...target,cache:'cold',metric:'frame-ms',unit:'ms'};
    const samples=[{...scope,group:'off',block:0,position:0,order:['off','on'],status:'ok',value}];
    assert.throws(()=>gh51PairedSummary(header,{groups:plan.groups,baseline:'off',candidate:'on',direction:'lower-is-better',attempts:1,scope},samples));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-series'],{input:JSON.stringify({header,plan,series,validity:[true],samples}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
  for(const validity of [null,[1],['true']]) {
    assert.throws(()=>gh51BlockProgress(series,validity));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-series'],{input:JSON.stringify({header,plan,series,validity,samples:[]}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,1);
    assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

// GH-164 AC-6: supported JSON leaves at depth 256 pass, while depth 257 fails.
test('GH-164 AC-6 enforces the exact formal series input depth', () => {
  const header={planId:'a'.repeat(64),runId:'formal-1'};
  const series={cache:'cold',validTarget:1,maxAttempts:1};
  for(const [count,accepted] of [[254,true],[255,false]]) {
    let extra=null; for(let i=0;i<count;i++) extra=[extra];
    const plan={extra};
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-series'],{input:JSON.stringify({header,plan,series,validity:[],samples:[]}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,actual.stderr);
    if(accepted) assert.equal(actual.stdout,JSON.stringify({series:{cache:'cold',status:'not-started',attempts:0,valid:0},comparisons:[]})+'\n');
    else assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

// GH-164 AC-6: active comparisons enforce both input and produced output depth boundaries.
test('GH-164 AC-6 enforces depth boundaries through comparisons', () => {
  const header={planId:'a'.repeat(64),runId:'formal-1'};
  const target={engine:'threejs',workload:'hud',stage:'display'};
  const comparison={baseline:'off',candidate:'on',primary:{metric:'frame-ms',unit:'ms',direction:'lower-is-better'},guardrails:[{metric:'prepare-ms',unit:'ms',direction:'lower-is-better'}]};
  const series={cache:'cold',validTarget:1,maxAttempts:1};
  const samples=['off','on'].flatMap((group,position)=>['frame-ms','prepare-ms'].map(metric=>({...target,cache:'cold',metric,unit:'ms',group,block:0,position,order:['off','on'],status:'ok',value:1})));
  for(const [path,count,accepted] of [['comparison',252,true],['comparison',253,false],['target',250,true],['target',251,false]]) {
    let extra=null; for(let i=0;i<count;i++) extra=[extra];
    const plan={target:path==='target'?{...target,extra}:target,groups:['off','on'],comparisons:[path==='comparison'?{...comparison,extra}:comparison]};
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-series'],{input:JSON.stringify({header,plan,series,validity:[true],samples}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,`${path}/${count}: ${actual.stderr}`);
    if(!accepted) assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

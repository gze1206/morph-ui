import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {readFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {summarizeGh51FormalRun} from '../tools/gh51-formal-summary.mjs';
import {readGh51RawSamples} from '../tools/phase2-benchmark.mjs';

// GH-164 AC-6: assemble preverified formal evidence into the actual JS report bytes.
test('GH-164 AC-6 assembles archived formal reports with JS', async () => {
  for(const [date,run] of [['2026-12-12','formal-20261212a'],['2026-12-14','formal-20261214a']]) {
    const dir=`docs/benchmarks/gh-51/${run}`;
    const planBytes=await readFile(`docs/benchmarks/gh-51/formal-${date}.json`);
    const plan=JSON.parse(planBytes);
    const freeze=JSON.parse(await readFile(`${dir}/freeze.json`,'utf8'));
    const report=await summarizeGh51FormalRun({planBytes,freeze,runDir:dir,runRef:dir});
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
  }
});

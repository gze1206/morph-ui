import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {gh51BlockProblems} from '../tools/gh51-summary.mjs';

// GH-164 AC-6: process evidence exclusions retain JS report bytes and reason order.
test('GH-164 AC-6 compares block evidence reasons with JS', () => {
  const clean={processesComplete:true,isolationAfter:'unchanged',fixed:{applied:true,after:{source:'clean',inputs:'unchanged',external:'unchanged'}},registration:{authenticated:true}};
  const cases=[clean,{}, {...clean,processesComplete:false,isolationAfter:null,registration:{authenticated:false}},
    {...clean,fixed:{applied:true,after:{source:'dirty',inputs:'changed',external:'changed'}}},
    {...clean,fixed:{applied:false,after:{source:'dirty'}}}, {...clean,isolationAfter:'changed'},
    {...clean,isolationAfter:['a',null,3],fixed:{applied:true,after:{source:42,inputs:null,external:{}}}},
    {...clean,fixed:{applied:true,after:0}}];
  for (const evidence of cases) {
    const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-problems'],{input:JSON.stringify(evidence),encoding:'utf8'});
    assert.equal(result.status,0,result.stderr);
    assert.equal(result.stdout,JSON.stringify(gh51BlockProblems(evidence))+'\n');
  }
});

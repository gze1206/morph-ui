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
    const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-problems'],{input:JSON.stringify(evidence),encoding:'utf8',timeout:30000});
    assert.equal(result.status,0,result.stderr);
    assert.equal(result.stdout,JSON.stringify(gh51BlockProblems(evidence))+'\n');
  }
});

// GH-164 AC-6: preserve JSON.parse numeric and string coercion and reject invalid input.
test('GH-164 AC-6 compares raw numeric, Unicode and malformed evidence', () => {
  const inputs=['{"isolationAfter":1e400}', '{"isolationAfter":-1e400}',
    '{"fixed":{"applied":true,"after":{"source":1e400}}}',
    '{"isolationAfter":-0}', '{"isolationAfter":1e-7}', '{"isolationAfter":123456789012345678901}',
    '{"isolationAfter":"한글\\n\\ud800"}', '{"isolationAfter":"old","isolationAfter":"new"}',
    '{"isolationAfter":[[1,null],["x",[2]]]}', 'true', '5', '"s"', '[]', 'null', '{'];
  for (const raw of inputs) {
    let expected;
    try { expected=JSON.stringify(gh51BlockProblems(JSON.parse(raw)))+'\n'; } catch { expected=null; }
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-problems'],{input:raw,encoding:'utf8',timeout:30000});
    assert.equal(actual.status,expected===null?1:0,`${raw}: ${actual.stderr}`);
    if (expected!==null) assert.equal(actual.stdout,expected,raw);
  }
});

// GH-164 AC-6: deeply nested input fails safely instead of overflowing the process stack.
test('GH-164 AC-6 rejects excessive evidence nesting safely', () => {
  const raw='{"isolationAfter":'+'['.repeat(1300)+'1'+']'.repeat(1300)+'}';
  const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-problems'],{input:raw,encoding:'utf8',timeout:30000});
  assert.equal(actual.status,1);
  assert.equal(actual.stderr.trim(),'depth-limit');
});

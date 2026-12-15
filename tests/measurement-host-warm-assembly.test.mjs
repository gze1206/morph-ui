import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {isDeepStrictEqual} from 'node:util';
import {gh51WarmPilotPlanRules,summarizeGh51WarmPilot,formatGh51WarmPilotSummary} from '../tools/gh51-warm-pilot.mjs';

// GH-164 AC-6: assemble the already-checked warm CLI inputs with actual JS functions.
test('GH-164 AC-6 warm assembly matches JS report bytes', () => {
  const rules=gh51WarmPilotPlanRules();
  const plan={groups:['off','on'],warmup:60,rules,summary:{attempts:2,comparisons:[{baseline:'off',candidate:'on'}]}};
  const blocks=[{block:1,problems:['failed'],outputs:{}},{block:0,problems:['failed'],outputs:{}}];
  const summarizer={commit:'a'.repeat(40),planCommit:'b'.repeat(40)};
  for(const ordered of [blocks,[...blocks].reverse()]) {
    assert.ok(isDeepStrictEqual(plan.rules,gh51WarmPilotPlanRules()));
    const expected=formatGh51WarmPilotSummary({summarizer,...summarizeGh51WarmPilot({plan,blocks:ordered})},{home:'',user:null})+'\n';
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-assemble'],{input:JSON.stringify({plan,blocks:ordered,summarizer}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);
    assert.equal(actual.stdout,expected);
  }
});

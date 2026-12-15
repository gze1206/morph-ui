import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {isDeepStrictEqual} from 'node:util';
import {gh51WarmPilotPlanRules} from '../tools/gh51-warm-pilot.mjs';

// GH-164 AC-2: match the registered JS warm CLI rule check.
test('GH-164 AC-2 warm registered rules match JS', () => {
  const rules=gh51WarmPilotPlanRules();
  const cases=[rules,Object.fromEntries(Object.entries(rules).reverse()),{...rules,validTarget:'30'},{...rules,validTarget:null},{...rules,warmupPolicy:true},{...rules,guards:[...rules.guards].reverse()},{...rules,extra:1},{...rules,guards:[rules.guards[0]]},null,[]];
  for(const item of cases) {
    const expected=isDeepStrictEqual(item,gh51WarmPilotPlanRules());
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-rules'],{input:JSON.stringify(item),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,expected?0:1,actual.stderr);
    if(expected) assert.equal(actual.stdout,'true\n'); else assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

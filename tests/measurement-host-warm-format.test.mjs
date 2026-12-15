import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {formatGh51WarmPilotSummary} from '../tools/gh51-warm-pilot.mjs';

// GH-164 AC-2: render the JS formatter bytes before the separate public-path check.
test('GH-164 AC-2 warm JSON indentation matches JS formatter', () => {
  const values=[{z:'한글😀\n',a:[null,true,0,-0,1e-7,{x:'a\\b"c'}],empty:{},array:[]},{'10':1,'2':2,a:3},[1,2,{x:false}],null];
  for(const value of values) {
    const expected=formatGh51WarmPilotSummary(value,{home:'',user:null})+'\n';
    const run=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-format'],{input:JSON.stringify(value),encoding:'utf8',timeout:30000});
    assert.equal(run.status,0,run.stderr);
    assert.equal(run.stdout,expected);
  }
});

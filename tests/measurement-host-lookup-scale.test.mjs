import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';

// GH-194: repeated lookups must not reparse a multi-megabyte object for every path.
test('GH-194 large fixture hash completes and matches JS',()=>{
  const files={},paths=[];
  for(let i=0;i<10000;i++) {
    const key=String(i).padStart(5,'0')+'x'.repeat(430);
    files[key]=i.toString(16).padStart(64,'0');
    if(i%10===0)paths.push(key);
  }
  const input=JSON.stringify({paths,files});
  assert.ok(Buffer.byteLength(input)>5_000_000);
  const reference=spawnSync('node',['tools/measurement-host-reference.mjs','fixture-hash'],{input,encoding:'utf8',timeout:30000});
  assert.equal(reference.status,0,reference.stderr);
  const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','fixture-hash'],{input,encoding:'utf8',timeout:30000});
  assert.equal(actual.status,0,`${actual.error?.code??''}: ${actual.stderr}`);
  assert.equal(actual.stdout,reference.stdout);
});

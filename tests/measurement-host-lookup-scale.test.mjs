import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {nearLimit} from './measurement-host-large-input.mjs';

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
  for(const shape of ['object-string','empty-objects','arrays']) {
    const deep=nearLimit({paths,files},shape),started=performance.now();
    const js=spawnSync('node',['tools/measurement-host-reference.mjs','fixture-hash'],{input:deep,encoding:'utf8',timeout:10000});
    const fs=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','fixture-hash'],{input:deep,encoding:'utf8',timeout:10000});
    assert.equal(js.status,0,js.stderr);assert.equal(fs.status,0,`${shape}: ${fs.error?.code??''} ${fs.stderr}`);
    assert.equal(fs.stdout,js.stdout);
    console.log(`fixture-hash shape=${shape} bytes=${Buffer.byteLength(deep)} elapsed_ms=${Math.round(performance.now()-started)} (JS+F#)`);
  }
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync, writeFileSync, rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';

// GH-164 AC-2: compare the actual JS CLI and F# file consumer.
test('GH-164 AC-2 public file CLI matches the actual JS reference', () => {
  const dir=mkdtempSync(join(tmpdir(),'morph-public-'));
  try {
    const safe=join(dir,'safe.txt'), privateFile=join(dir,'private.txt');
    writeFileSync(safe,'public data');
    writeFileSync(privateFile,'/home/someone/secret');
    const encoded=join(dir,'encoded.txt');
    writeFileSync(encoded, JSON.stringify({x:Buffer.from('/home/someone/private').toString('base64'), path:'C:\\Users\\another\\x'}));
    for(const files of [[safe],[safe,privateFile],[encoded],[privateFile,encoded]]) {
      const js=spawnSync(process.execPath,['tools/check-gh51-public.mjs',...files],{encoding:'utf8'});
      const fs=spawnSync('dotnet',[process.env.MORPH_PUBLIC_DLL || 'tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','public-check-files',...files],{encoding:'utf8'});
      assert.equal(fs.status,js.status,fs.stderr);
      assert.equal(fs.stdout,js.stdout);
    }
  } finally { rmSync(dir,{recursive:true,force:true}); }
});

// GH-164 AC-2: inputs outside the file CLI contract must fail closed.
test('GH-164 AC-2 public file CLI rejects unsupported and missing inputs', () => {
  const dir=mkdtempSync(join(tmpdir(),'morph-public-'));
  const run=(...files)=>spawnSync('dotnet',[process.env.MORPH_PUBLIC_DLL || 'tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','public-check-files',...files],{encoding:'utf8'});
  try {
    assert.notEqual(run().status,0);
    assert.notEqual(run(join(dir,'missing')).status,0);
    const unsupported=join(dir,'unsupported'); writeFileSync(unsupported,'public İ');
    assert.notEqual(run(unsupported).status,0);
    const large=join(dir,'large'); writeFileSync(large,Buffer.alloc(16*1024*1024+1,32));
    assert.notEqual(run(large).status,0);
  } finally { rmSync(dir,{recursive:true,force:true}); }
});

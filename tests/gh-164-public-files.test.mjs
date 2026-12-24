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
    for(const files of [[safe],[safe,privateFile]]) {
      const js=spawnSync(process.execPath,['tools/check-gh51-public.mjs',...files],{encoding:'utf8'});
      const fs=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','public-check-files',...files],{encoding:'utf8'});
      assert.equal(fs.status,js.status,fs.stderr);
      assert.equal(fs.stdout,js.stdout);
    }
  } finally { rmSync(dir,{recursive:true,force:true}); }
});

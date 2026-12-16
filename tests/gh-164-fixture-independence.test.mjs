import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtempSync,mkdirSync,copyFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {dirname,join,resolve} from 'node:path';
import {spawnSync} from 'node:child_process';

test('approval contract runs without the live JS source files', {timeout:180000},()=>{
 const root=mkdtempSync(join(tmpdir(),'gh164-approval-isolated-'));
 try {
  const files=['tests/gh-174-warm-approval.test.mjs','docs/benchmarks/gh-51/pilot-2026-12-12-warm.json','docs/benchmarks/gh-51/pilot-2026-12-12-warm60.json','tools/measurement-host-approvals.json',...['MeasurementHost.dll','MeasurementHost.deps.json','MeasurementHost.runtimeconfig.json','FSharp.Core.dll'].map(x=>`tools/MeasurementHost/bin/Debug/net11.0/${x}`)];
  for(const file of files){const dest=join(root,file);mkdirSync(dirname(dest),{recursive:true});copyFileSync(resolve(file),dest);}
  const env={...process.env};delete env.NODE_TEST_CONTEXT;
  const result=spawnSync(process.execPath,['--test','tests/gh-174-warm-approval.test.mjs'],{cwd:root,encoding:'utf8',timeout:150000,env});
  assert.equal(result.status,0,`${result.stdout}\n${result.stderr}`);
  assert.match(result.stdout,/# pass 2/);
 } finally {rmSync(root,{recursive:true,force:true});}
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtempSync,writeFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join,resolve} from 'node:path';
import {spawnSync} from 'node:child_process';

test('GH-194 actual runner fixture hashes match the F# hash command', {timeout:120000},()=>{
  const root=mkdtempSync(join(tmpdir(),'gh194-runner-'));
  try{
    const runner=resolve('runtimes/threejs/gh51-browser-runner.mjs'),dll=resolve('tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll');
    for(const surrogate of ['\ud800','\udc00']){
      const playwright=join(root,`playwright-${surrogate}.mjs`);
      writeFileSync(playwright,`export const chromium={launch:async()=>({version:()=>"fake-browser",close:async()=>{},newPage:async()=>({goto:async()=>{},focus:async()=>{},keyboard:{press:async()=>{}},evaluate:async(fn,arg)=>arg==='focus:attached'?true:arg==='focus:active'?'control':{metrics:{}}})})};`);
      for(const workload of ['wrappers','hud','inventory-24','inventory-100']){
      const js=spawnSync(process.execPath,[runner,'fake-browser',playwright,'-','pass-off',workload,'0'],{encoding:'utf8',timeout:30000});
      assert.equal(js.status,0,`${workload}: ${js.stderr}`);const actual=JSON.parse(js.stdout);
      const files=actual.fixtureFiles,paths=Object.keys(files),host=spawnSync('dotnet',[dll,'fixture-hash'],{input:JSON.stringify({paths,files}),encoding:'utf8',timeout:15000});
      assert.equal(host.status,0,`${workload}: ${host.stderr}`);assert.equal(host.stdout,actual.fixtureSha256+'\n',workload);
      }
      const missing=spawnSync(process.execPath,[runner,'fake-browser',join(root,`missing-${surrogate}.mjs`),'-','pass-off','hud','0'],{encoding:'utf8',timeout:30000});
      assert.notEqual(missing.status,0);assert.equal(missing.stdout,'');
    }
  }finally{rmSync(root,{recursive:true,force:true});}
});

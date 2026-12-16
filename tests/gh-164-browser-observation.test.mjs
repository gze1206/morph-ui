import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {readFile} from 'node:fs/promises';
import {resolve, dirname, basename} from 'node:path';
import {mkdtempSync, rmSync, writeFileSync, symlinkSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {chromium} from '../public-playground/node_modules/playwright-core/index.mjs';
const dll=resolve('tools/MeasurementBrowser/bin/Debug/net11.0/MeasurementBrowser.dll');
const browser=process.env.GH164_BROWSER;
test('F# browser observation matches real JS Playwright on the same Chromium',async()=>{
 assert.ok(browser,'GH164_BROWSER must point to Chromium 1194');
 const js=await chromium.launch({executablePath:browser,headless:true,timeout:30000});
 let version;try{version=js.version();}finally{await js.close();}
 const result=spawnSync('dotnet',[dll,'observe-browser',browser],{encoding:'utf8',timeout:60000});
 assert.equal(result.status,0,result.stderr);
 const actual=JSON.parse(result.stdout);
 assert.deepEqual(actual,{version,sha256:createHash('sha256').update(await readFile(browser)).digest('hex'),playwright:'1.56.0'});
});
test('browser observation rejects invalid paths without output',()=>{
 const temp=mkdtempSync(join(tmpdir(),'gh164-browser-'));
 const bad=join(temp,'not-a-browser');writeFileSync(bad,'not an executable');
 try { for(const path of ['relative-browser',resolve('missing-browser'),temp,bad]){
  const result=spawnSync('dotnet',[dll,'observe-browser',path],{encoding:'utf8',timeout:60000});
  assert.equal(result.status,1,result.stderr);assert.equal(result.stdout,'');assert.equal(result.stderr,'invalid-input\n');
 }} finally {rmSync(temp,{recursive:true,force:true});}
});

test('browser observation rejects a linked ancestor before launching',()=>{
 const temp=mkdtempSync(join(tmpdir(),'gh164-link-'));
 try {
  const link=join(temp,'alias');symlinkSync(dirname(browser),link,process.platform==='win32'?'junction':'dir');
  const result=spawnSync('dotnet',[dll,'observe-browser',join(link,basename(browser))],{encoding:'utf8',timeout:60000});
  assert.equal(result.status,1,result.stderr);assert.equal(result.stdout,'');assert.equal(result.stderr,'invalid-input\n');
 } finally {rmSync(temp,{recursive:true,force:true});}
});

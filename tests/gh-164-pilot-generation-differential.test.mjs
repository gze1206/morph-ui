import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {existsSync, mkdtempSync, readFileSync, rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {buildGh51PilotPlan} from '../tools/gh51-pilot-plan.mjs';

const hash = 'a'.repeat(64);
const facts = {commit:'b'.repeat(40),hostHash:hash,runtime:'11.0.0',browser:{version:'141.0.7390.37',sha256:hash,playwright:'1.56.0'},platform:'win32-x64',collectorHash:hash,inputs:[{path:'tests/fixtures/phase2/wrappers.json',sha256:hash}],os:'Windows 11',cpu:'Intel CPU',node:{version:'22.11.0',platform:'win32-x64',sha256:hash},jsPlaywright:{version:'1.56.1',sha256:hash}};
const oldOptions = {commit:facts.commit,node:'C:/gh51/node.exe',browser:'C:/gh51/browser.exe',playwright:'C:/gh51/index.mjs',inputs:facts.inputs,external:[],host:{os:facts.os,cpu:facts.cpu,runtime:'node v22.11.0'},browserVersion:facts.browser.version,tools:'playwright-core 1.56.1',cache:'warm',privacy:{home:'C:/Users/example',user:'example'}};

// This classifier must reject crashes, launch errors and timeouts as well as unexpected output.
function assertPilotRejection(result) {
 assert.equal(result.error, undefined);
 assert.equal(result.signal, null);
 assert.equal(result.status, 1);
 assert.equal(result.stdout, '');
 assert.equal(result.stderr, 'invalid-input\n');
}

test('GH-164 AC-9: F# 거부 판정은 충돌과 잘못된 오류 출력을 수용하지 않는다', () => {
 assertPilotRejection({status:1,stdout:'',stderr:'invalid-input\n',error:undefined,signal:null});
 for (const result of [
  {status:null,stdout:'',stderr:'',error:new Error('spawn failed'),signal:null},
  {status:1,stdout:'',stderr:'invalid-input\n',error:new Error('spawn failed'),signal:null},
  {status:1,stdout:'',stderr:'invalid-input\n',error:undefined,signal:'SIGKILL'},
  {status:null,stdout:'',stderr:'',error:undefined,signal:'SIGKILL'},
  {status:2,stdout:'',stderr:'invalid-input\n',error:undefined,signal:null},
  {status:1,stdout:'',stderr:'crash\n',error:undefined,signal:null},
  {status:1,stdout:'unexpected',stderr:'invalid-input\n',error:undefined,signal:null},
 ]) assert.throws(() => assertPilotRejection(result));
});

test('GH-164 AC-9: 실제 JS 생성기와 F# 계획 생성은 웜 정책과 경계를 공유한다', () => {
 const dir=mkdtempSync(join(tmpdir(),'gh164-plan-diff-'));
 const cases = [
  {warmup:59,attempts:6,js:false,fs:false}, {warmup:60,attempts:6,js:true,fs:true},
  {warmup:61,attempts:6,js:true,fs:true}, {warmup:1000,attempts:6,js:true,fs:true},
  {warmup:1001,attempts:6,js:false,fs:false}, {warmup:60.5,attempts:6,js:false,fs:false},
  {warmup:'60',attempts:6,js:false,fs:false}, {warmup:null,attempts:6,js:false,fs:false},
  {warmup:60,attempts:1,js:true,fs:true}, {warmup:60,attempts:4096,js:true,fs:true},
  {warmup:60,attempts:0,js:true,fs:false}, {warmup:60,attempts:4097,js:true,fs:false},
  {warmup:60,attempts:1.5,js:true,fs:false}, {warmup:60,attempts:'6',js:true,fs:false},
  {warmup:60,attempts:null,js:true,fs:false},
 ];
 try {
  for (const [i, input] of cases.entries()) {
   const path=join(dir,`plan-${i}.json`);
   let js;
   if (input.js) js=JSON.parse(buildGh51PilotPlan({...oldOptions,warmup:input.warmup,attempts:input.attempts}));
   else assert.throws(() => buildGh51PilotPlan({...oldOptions,warmup:input.warmup,attempts:input.attempts}), /warm-up/i);
   const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-plan-create-fixture',path],{input:JSON.stringify({request:{seriesId:'fsharp-test',warmup:input.warmup,attempts:input.attempts},facts}),encoding:'utf8',timeout:30000});
   if (input.fs) {
    assert.equal(result.error,undefined); assert.equal(result.signal,null); assert.equal(result.status,0,result.stderr); assert.equal(result.stdout,''); assert.equal(result.stderr,'');
    const fs=JSON.parse(readFileSync(path,'utf8')); assert.deepEqual(fs.rules,js.rules); assert.equal(fs.warmup,js.warmup); assert.equal(fs.attempts,js.summary.attempts);
   } else { assertPilotRejection(result); assert.equal(existsSync(path),false); }
  }
 } finally { rmSync(dir,{recursive:true,force:true}); }
});

test('GH-164 AC-9: 예비 계획 안내는 새 계열 생성 경로와 승인 경계를 명시한다', () => {
 const guide=readFileSync('docs/benchmarks/gh-51/README.md','utf8');
 assert.match(guide,/pilot-plan-create <요청\.json> <새 계획\.json>/);
 assert.match(guide,/fsharpSeries/);
});

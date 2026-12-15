import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {readFileSync} from 'node:fs';
import {provenanceCheck,requireThreeGroups} from '../runtimes/threejs/gh51-group-checks.js';
import {compareWrapperGroups} from '../runtimes/threejs/gh51-wrapper-compare.js';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';

const run=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-provenance'],{input:JSON.stringify(input),encoding:'utf8',timeout:10000});
const fixture=()=>['pass-off','pass-on','manual-optimized'].map((group,i)=>({group,sourceCommit:'a'.repeat(40),sourceClean:true,flattenStaticWrappers:[false,true,null][i],artifactSha256:'b'.repeat(64),fixtureSha256:'c'.repeat(64),replaySha256:'d'.repeat(64)}));
const actualText=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-provenance'],{input,encoding:'utf8',timeout:10000});

test('GH-190 archived formal classification and wrapper provenance agree for all orders',()=>{
  const plan=JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
  for(let attempt=0;attempt<6;attempt++)for(const mutation of ['valid','sourceClean','commit','coercion'])for(const status of ['ok','not-run','exit-failed']){
    const ev=JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`));
    const records=ev.processRecords.map(x=>JSON.parse(Buffer.from(x.stdoutBase64,'base64').toString('utf8'))),baseline=records.find(x=>x.group==='pass-off');
    if(mutation==='sourceClean')baseline.sourceClean=false;if(mutation==='commit')baseline.sourceCommit='bad';if(mutation==='coercion')baseline.sourceCommit={toString:null};
    const processes=ev.processRecords.map((x,i)=>({...x,stdoutBase64:Buffer.from(JSON.stringify(records[i])).toString('base64')}));processes[0].status=status;
    const classified=classifyGh51FormalAttempt(plan,plan.series[0],attempt,{...ev,processRecords:processes});
    let compared;try{compared=compareWrapperGroups(records);}catch(error){assert.ok(error instanceof TypeError);}
    const result=run({records}),label=`${attempt}/${mutation}/${status}`;
    if(compared){assert.equal(result.status,0,`${label}: ${result.stderr}`);assert.equal(result.stdout,JSON.stringify(compared.checks.provenance)+'\n',label);}else{assert.equal(result.status,1,label);assert.equal(result.stderr.trim(),'invalid-input');}
    if(status==='ok'){assert.equal(classified.readiness.status,compared?.status??'error',label);if(compared)assert.equal(classified.readiness.status==='pass',Object.values(compared.checks).every(x=>x===true)&&compared.unverified.length===0,label);}else assert.equal(classified.readiness.status,'not-compared',label);
  }
});

test('GH-190 JS source conversion returns a result or explicitly rejects conversion errors',()=>{
  for(const value of [{toString:null},{toString:1,valueOf:1},{toString:'x',valueOf:{}},{valueOf:null},{valueOf:1},[{toString:null}],[[{valueOf:1}]],['a'.repeat(40)],[null],[]]){
    const records=fixture();records[0].sourceCommit=value;let expected;try{expected=provenanceCheck(records,requireThreeGroups(records));}catch(error){assert.ok(error instanceof TypeError);}
    const actual=run({records});if(expected===undefined){assert.equal(actual.status,1,actual.stderr);assert.equal(actual.stderr.trim(),'invalid-input');}else{assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');}
  }
});

test('GH-190 provenance stdin size and large structures are bounded and match JS',()=>{
  const records=fixture();records[0]['\ud800']=1;records[1]['\udc00']={a:[1,2]};
  const raw=JSON.stringify({records}),expected=JSON.stringify(provenanceCheck(records,requireThreeGroups(records)))+'\n',limit=8*1024*1024,padded=raw+' '.repeat(limit-Buffer.byteLength(raw));
  const accepted=actualText(padded);assert.equal(accepted.status,0,accepted.stderr);assert.equal(accepted.stdout,expected);
  const rejected=actualText(padded+' ');assert.equal(rejected.status,1);assert.equal(rejected.stderr.trim(),'invalid-input');
  const wide=fixture();for(const item of wide){item.extra=Object.fromEntries(Array.from({length:30000},(_,i)=>[`k${i}`,i]));item.values=Array.from({length:30000},(_,i)=>i);}
  const input=JSON.stringify({records:wide});assert.ok(Buffer.byteLength(input)<limit);const start=performance.now(),large=actualText(input);assert.ok(performance.now()-start<10000);assert.equal(large.status,0,large.stderr);assert.equal(large.stdout,JSON.stringify(provenanceCheck(wide,requireThreeGroups(wide)))+'\n');
});
test('GH-190 wrapper provenance matches JS group permutations and field boundaries',()=>{
  const original=fixture(),cases=[[original[0],original[1],original[2]],[original[0],original[2],original[1]],[original[1],original[0],original[2]],[original[1],original[2],original[0]],[original[2],original[0],original[1]],[original[2],original[1],original[0]]];
  for(const field of ['sourceCommit','sourceClean','flattenStaticWrappers','artifactSha256','fixtureSha256','replaySha256'])for(const index of [0,1,2])for(const value of [undefined,null,true,false,0,-0,1e21,1e-7,'',[],{},'a'.repeat(40),'a'.repeat(64),'\ud800','\udc00']){
    const records=fixture();if(value===undefined)delete records[index][field];else records[index][field]=value;cases.push(records);
  }
  for(const records of cases){const expected=provenanceCheck(records,requireThreeGroups(records)),actual=run({records});assert.equal(actual.status,0,`${JSON.stringify(records)}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');}
  for(const suffix of ['\n','\r','\r\n','\u2028','\u2029']){const records=fixture();for(const record of records)record.sourceCommit+=suffix;const actual=run({records});assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(provenanceCheck(records,requireThreeGroups(records)))+'\n');}
});

test('GH-190 wrapper provenance explicitly rejects invalid groups and JS coercion errors',()=>{
  const malformed=[[],[...fixture().slice(0,2)],fixture().map(x=>({...x,group:'pass-off'}))];
  for(const records of malformed){assert.throws(()=>requireThreeGroups(records));const actual=run({records});assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');}
  const records=fixture();records[0].sourceCommit={toString:null};assert.throws(()=>provenanceCheck(records,requireThreeGroups(records)),TypeError);const actual=run({records});assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');
});

test('GH-190 wrapper provenance preserves duplicate escaped keys and depth boundary',()=>{
  const records=fixture(),raw=JSON.stringify({records}).replace('"sourceClean":true','"sourceClean":false,"source\\u0043lean":true');
  const parsed=JSON.parse(raw),actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-provenance'],{input:raw,encoding:'utf8',timeout:10000});assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(provenanceCheck(parsed.records,requireThreeGroups(parsed.records)))+'\n');
  for(const [depth,accepted] of [[255,true],[256,false]]){let extra=null;for(let i=0;i<depth;i++)extra=[extra];const result=run({records,extra});assert.equal(result.status,accepted?0:1,result.stderr);if(!accepted)assert.equal(result.stderr.trim(),'depth-limit');}
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {provenanceCheck,requireThreeGroups} from '../runtimes/threejs/gh51-group-checks.js';

const run=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-provenance'],{input:JSON.stringify(input),encoding:'utf8',timeout:10000});
const fixture=()=>['pass-off','pass-on','manual-optimized'].map((group,i)=>({group,sourceCommit:'a'.repeat(40),sourceClean:true,flattenStaticWrappers:[false,true,null][i],artifactSha256:'b'.repeat(64),fixtureSha256:'c'.repeat(64),replaySha256:'d'.repeat(64)}));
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

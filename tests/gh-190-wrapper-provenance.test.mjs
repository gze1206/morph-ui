import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {provenanceCheck,requireThreeGroups} from '../runtimes/threejs/gh51-group-checks.js';

const run=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','wrapper-provenance'],{input:JSON.stringify(input),encoding:'utf8',timeout:10000});
const fixture=()=>['pass-off','pass-on','manual-optimized'].map((group,i)=>({group,sourceCommit:'a'.repeat(40),sourceClean:true,flattenStaticWrappers:[false,true,null][i],artifactSha256:'b'.repeat(64),fixtureSha256:'c'.repeat(64),replaySha256:'d'.repeat(64)}));
test('GH-190 wrapper provenance matches JS group permutations and field boundaries',()=>{
  const cases=[fixture(),fixture().reverse()];
  for(const field of ['sourceCommit','sourceClean','flattenStaticWrappers','artifactSha256','fixtureSha256','replaySha256'])for(const index of [0,1,2])for(const value of [undefined,null,true,false,0,-0,1e21,1e-7,'',[],{},'a'.repeat(40),'a'.repeat(64),'\ud800','\udc00']){
    const records=fixture();if(value===undefined)delete records[index][field];else records[index][field]=value;cases.push(records);
  }
  for(const records of cases){const expected=provenanceCheck(records,requireThreeGroups(records)),actual=run({records});assert.equal(actual.status,0,`${JSON.stringify(records)}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');}
});

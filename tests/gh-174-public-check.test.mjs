import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {gh51PublicFindings} from '../tools/gh51-public.mjs';

const run=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','public-check'],{input:JSON.stringify(input),encoding:'utf8',timeout:15000});

test('GH-174 public check agrees with JS for raw, escaped, encoded and base64 paths',()=>{
  const privacy={home:'C:\\Users\\alice',user:'alice'};
  const base64=(text,encoding='utf8')=>Buffer.from(text,encoding).toString('base64');
  const values=[
    '', 'public/path', 'C:\\Users\\alice\\secret', '/home/bob/file', '/Users/carol/out', 'alice-work', 'MALICE',
    '{"path":"C:\\\\Users\\\\alice\\\\out"}',String.raw`C:\u005cUsers\u005calice`,
    'C:%5CUsers%5Calice', '%2Fhome%2Fsomeone%2Ffile', '%E0%A4%A', '%255Chome%255Calice',
    JSON.stringify({payload:base64('/home/bob/private')}),JSON.stringify({other:base64('C:\\Users\\alice','utf16le')}),
    JSON.stringify({payload:base64('public data only')}),`${base64('/home/bob/private')} ${base64('/home/bob/private')}`,
    JSON.stringify({'\ud800':'public','\udc00':'/home/bob'}),String.raw`{"\ud800":"ok"}`
  ];
  for(const text of values){const expected=gh51PublicFindings(text,privacy).length===0,actual=run({text,privacy});assert.equal(actual.status,0,`${JSON.stringify(text)}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify({safe:expected})+'\n',JSON.stringify(text));}
  for(const user of ['a','ab','bob','alice',null])for(const text of ['bob','/bob/','ALICE-PC','public']){const p={home:'',user};const expected=gh51PublicFindings(text,p).length===0,actual=run({text,privacy:p});assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify({safe:expected})+'\n',`${user}/${text}`);}
});

test('GH-174 public check explicitly rejects unsupported non-ASCII text and privacy',()=>{
  for(const input of [{text:'public 한글',privacy:{home:'',user:'alice'}},{text:'public',privacy:{home:'/home/홍길동',user:'x'}},{text:'public',privacy:{home:'',user:'İ'}}]){
    assert.equal(gh51PublicFindings(input.text,input.privacy).length,0);const actual=run(input);assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

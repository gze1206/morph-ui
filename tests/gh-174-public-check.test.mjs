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
    JSON.stringify({'\ud800':'public','\udc00':'/home/bob'}),String.raw`{"\ud800":"ok"}`,'public 한글', '\rAB\\x', '/home/\ufeff', '/home/K', '\u2028alice\\file'
  ];
  for(const text of values){const expected=gh51PublicFindings(text,privacy).length===0,actual=run({text,privacy});assert.equal(actual.status,0,`${JSON.stringify(text)}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify({safe:expected})+'\n',JSON.stringify(text));}
  for(const user of ['a','ab','bob','alice',null])for(const text of ['bob','/bob/','ALICE-PC','public','\rab\\x','ab\r','\u2028ab\\x']){const p={home:'',user};const expected=gh51PublicFindings(text,p).length===0,actual=run({text,privacy:p});assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify({safe:expected})+'\n',`${user}/${text}`);}
  for(const home of [null,false,0,'']){const p={home,user:'a.b'};for(const text of ['a.b-work','axb-work','public']){const actual=run({text,privacy:p});assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify({safe:gh51PublicFindings(text,p).length===0})+'\n');}}
});

test('GH-174 public check explicitly rejects non-ASCII privacy and unsupported case folding',()=>{
  for(const input of [{text:'public İ',privacy:{home:'',user:'alice'}},{text:String.raw`public \u0130`,privacy:{home:'',user:'alice'}},{text:JSON.stringify({x:Buffer.from('public İ data').toString('base64')}),privacy:{home:'',user:'alice'}},{text:'public',privacy:{home:'/home/홍길동',user:'x'}},{text:'public',privacy:{home:'',user:'İ'}}]){
    assert.equal(gh51PublicFindings(input.text,input.privacy).length,0);const actual=run(input);assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

test('GH-174 public check respects the 8 MiB input boundary',()=>{
  const privacy={home:'',user:'alice'},limit=8*1024*1024,empty=JSON.stringify({text:'',privacy});
  const text=' '.repeat(limit-Buffer.byteLength(empty)),input={text,privacy};
  assert.equal(Buffer.byteLength(JSON.stringify(input)),limit);assert.equal(gh51PublicFindings(text,privacy).length,0);
  const actual=run(input);assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,'{"safe":true}\n');
  const over=run({...input,text:text+' '});assert.equal(over.status,1);assert.equal(over.stderr.trim(),'invalid-input');
});

test('GH-174 public check rejects malformed privacy as JS does',()=>{
  for(const privacy of [{home:{},user:'alice'},{home:1,user:'alice'},{home:'',user:false},{home:'',user:[]}]){
    assert.throws(()=>gh51PublicFindings('public',privacy));const actual=run({text:'public',privacy});assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'invalid-input');
  }
});

test('GH-174 scans a large base64 value against JS within the process limit',()=>{
  const privacy={home:'',user:'alice'},text='Y'.repeat(1024*1024);
  const expected=gh51PublicFindings(text,privacy).length===0,actual=run({text,privacy});
  assert.equal(actual.error,undefined);assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify({safe:expected})+'\n');
});

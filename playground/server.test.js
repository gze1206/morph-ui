import {test} from 'node:test';
import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {readFile} from 'node:fs/promises';
import {fileURLToPath} from 'node:url';
const dir=fileURLToPath(new URL('.',import.meta.url));

test('invalid source is rejected without changing the original', {timeout:60000}, async () => {
  const port=0; let origin;
  const env={...process.env,PORT:String(port)};
  const server=spawn(process.execPath,['server.js'],{cwd:dir,env,stdio:['ignore','pipe','pipe']});
  try {
    const address=await new Promise((resolve,reject)=>{server.stdout.once('data',chunk=>resolve(String(chunk).trim()));server.once('error',reject);server.once('exit',code=>reject(new Error(`server exited ${code}`)));});
    origin=address.match(/http:\/\/127\.0\.0\.1:\d+/)[0];
    const state=await (await fetch(origin+'/api/state')).json();
    const before=await readFile(new URL('../demo/inventory/Program.fs',import.meta.url),'utf8');
    const result=await fetch(origin+'/api/save',{method:'POST',headers:{'Content-Type':'application/json',Origin:origin,'X-Morph-Token':state.token},body:JSON.stringify({hash:state.hash,source:'this is not valid F#'})});
    assert.equal(result.status,500);
    assert.equal(await readFile(new URL('../demo/inventory/Program.fs',import.meta.url),'utf8'),before);
    const rejected=await fetch(origin+'/api/save',{method:'POST',headers:{'Content-Type':'application/json',Origin:'http://example.com','X-Morph-Token':state.token},body:'{}'});
    assert.equal(rejected.status,403);
  } finally { server.kill(); }
});

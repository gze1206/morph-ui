import {test} from 'node:test';
import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {readFile} from 'node:fs/promises';
import {fileURLToPath} from 'node:url';
const dir=fileURLToPath(new URL('.',import.meta.url));

test('initial render works and invalid source leaves the original unchanged', {timeout:240000}, async () => {
  const port=0; let origin;
  const env={...process.env,PORT:String(port)};
  const server=spawn(process.execPath,['server.js'],{cwd:dir,env,stdio:['ignore','pipe','pipe']});
  try {
    const address=await new Promise((resolve,reject)=>{server.stdout.once('data',chunk=>resolve(String(chunk).trim()));server.once('error',reject);server.once('exit',code=>reject(new Error(`server exited ${code}`)));});
    origin=address.match(/http:\/\/127\.0\.0\.1:\d+/)[0];
    const state=await (await fetch(origin+'/api/state')).json();
    const before=await readFile(new URL('../demo/inventory/Program.fs',import.meta.url),'utf8');
    const rendered=await fetch(origin+'/api/render?count=24&columns=6',{method:'POST',headers:{'Content-Type':'application/json',Origin:origin,'X-Morph-Token':state.token},body:JSON.stringify({hash:state.hash,source:before})});
    assert.equal(rendered.status,200);
    assert.ok((await rendered.json()).document.root);
    assert.equal((await fetch(origin+'/games/assets/ui/panel-frame-small.png')).status,200);
    const result=await fetch(origin+'/api/save',{method:'POST',headers:{'Content-Type':'application/json',Origin:origin,'X-Morph-Token':state.token},body:JSON.stringify({hash:state.hash,source:'this is not valid F#'})});
    assert.equal(result.status,500);
    assert.equal(await readFile(new URL('../demo/inventory/Program.fs',import.meta.url),'utf8'),before);
    const rejected=await fetch(origin+'/api/save',{method:'POST',headers:{'Content-Type':'application/json',Origin:'http://example.com','X-Morph-Token':state.token},body:'{}'});
    assert.equal(rejected.status,403);
  } finally { server.kill(); }
});

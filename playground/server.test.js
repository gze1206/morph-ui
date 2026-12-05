import {test} from 'node:test';
import {applyExample} from './inventory-example.js';
import assert from 'node:assert/strict';
import {spawn, execFileSync} from 'node:child_process';
import {gunzipSync} from 'node:zlib';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {readFile} from 'node:fs/promises';
import {fileURLToPath} from 'node:url';
const dir=fileURLToPath(new URL('.',import.meta.url));

test('initial render works and invalid source leaves the original unchanged', {timeout:360000}, async t => {
  const port=0; let origin;
  const env={...process.env,PORT:String(port)};
  const server=spawn(process.execPath,['server.js'],{cwd:dir,env,stdio:['ignore','pipe','pipe']});
  try {
    const address=await new Promise((resolve,reject)=>{server.stdout.once('data',chunk=>resolve(String(chunk).trim()));server.once('error',reject);server.once('exit',code=>reject(new Error(`server exited ${code}`)));});
    origin=address.match(/http:\/\/127\.0\.0\.1:\d+/)[0];
    await t.test('serves the Playground page and static resources', async () => {
      for (const [path, type] of [
        ['/', 'text/html'],
        ['/runtimes/threejs/uil-loader.js', 'text/javascript'],
        ['/games/assets/ui/panel-frame-small.png', 'image/png'],
      ]) {
        const response = await fetch(origin + path);
        assert.equal(response.status, 200, path);
        assert.equal(response.headers.get('content-type')?.split(';')[0], type, path);
        await response.arrayBuffer();
      }
    });
    await t.test('returns client errors for unavailable and malformed static paths', async () => {
      for (const [path, status, error] of [
        ['/playground/missing.css', 404, '찾을 수 없습니다.'],
        ['/games/assets/ui/', 404, '찾을 수 없습니다.'],
        ['/playground/server.js', 404, '찾을 수 없습니다.'],
        ['/playground/%', 400, '잘못된 경로입니다.'],
      ]) {
        const response = await fetch(origin + path);
        assert.equal(response.status, status, path);
        assert.deepEqual(await response.json(), {error});
      }
    });
    const state=await (await fetch(origin+'/api/state')).json();
    const before=await readFile(new URL('../demo/inventory/InventoryPanel.fs',import.meta.url),'utf8');
    const rendered=await fetch(origin+'/api/render?count=24&columns=6',{method:'POST',headers:{'Content-Type':'application/json',Origin:origin,'X-Morph-Token':state.token},body:JSON.stringify({hash:state.hash,source:before,theme:state.theme})});
    assert.equal(rendered.status,200);
    const original=(await rendered.json()).document;
    assert.ok(original.root);
    const changed=await fetch(origin+'/api/render?count=24&columns=6',{method:'POST',headers:{'Content-Type':'application/json',Origin:origin,'X-Morph-Token':state.token},body:JSON.stringify({hash:state.hash,source:before,theme:state.theme.replace('#FFE5A0','#112233')})});
    assert.equal(changed.status,200);
    assert.notDeepEqual((await changed.json()).document,original);
    const patched=applyExample(before);
    const renderSource=async source => {
      const response=await fetch(origin+'/api/render?count=24',{method:'POST',headers:{'Content-Type':'application/json',Origin:origin,'X-Morph-Token':state.token},body:JSON.stringify({hash:state.hash,source,theme:state.theme})});
      assert.equal(response.status,200);
      return (await response.json()).document;
    };
    const example=await renderSource(patched);
    const renamed=await renderSource(patched.replace('등급순", SortKey.Rarity','레어도순", SortKey.Rarity'));
    const find=(node, suffix) => node.id.endsWith(suffix) ? node : (node.children || []).map(child=>find(child,suffix)).find(Boolean);
    assert.equal(find(example.root,'/nsort-2').events.click,'sort:rarity');
    assert.equal(find(renamed.root,'/nsort-2').text,'레어도순');
    assert.equal(find(renamed.root,'/nsort-2').events.click,'sort:rarity');
    assert.equal(find(example.root,'/nslots').children[6].layout.x,0);
    find(renamed.root,'/nsort-2').text='등급순';
    assert.deepEqual(renamed,example);
    const result=await fetch(origin+'/api/save',{method:'POST',headers:{'Content-Type':'application/json',Origin:origin,'X-Morph-Token':state.token},body:JSON.stringify({hash:state.hash,source:'this is not valid F#',theme:state.theme})});
    assert.equal(result.status,500);
    assert.equal(await readFile(new URL('../demo/inventory/InventoryPanel.fs',import.meta.url),'utf8'),before);
    const rejected=await fetch(origin+'/api/save',{method:'POST',headers:{'Content-Type':'application/json',Origin:'http://example.com','X-Morph-Token':state.token},body:'{}'});
    assert.equal(rejected.status,403);
  } finally { server.kill(); }
});

// Snapshot for the viewport layout, 24 slots and 10 columns.
test('inventory output matches the viewport snapshot', {timeout:120000}, async () => {
  const output=join(tmpdir(), `morph-inventory-${process.pid}.json`);
  try {
    execFileSync('dotnet',['run','--project',join(dir,'../demo/inventory'),'--','24',output,'10']);
    const actual=JSON.parse(await readFile(output,'utf8'));
    const expected=JSON.parse(gunzipSync(await readFile(join(dir,'fixtures/inventory-before.json.gz'))).toString());
    assert.deepEqual(actual,expected);
  } finally { (await import('node:fs/promises')).rm(output,{force:true}); }
});

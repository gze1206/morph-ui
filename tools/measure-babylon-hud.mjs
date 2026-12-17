import { chromium } from '../public-playground/node_modules/playwright-core/index.mjs';
import { createServer } from 'node:http';
import { readFile, stat, writeFile } from 'node:fs/promises';
import { cpus, platform, release } from 'node:os';
import { execFileSync } from 'node:child_process';
import { resolve } from 'node:path';
import { createHash } from 'node:crypto';
execFileSync(process.execPath, ['tools/build-babylon-hud.mjs']);
const dir = resolve('out/babylon-hud');
const server = createServer(async (req,res) => {
  const name = req.url.slice(1);
  if (!['index.html','main.mjs','direct.html','direct.mjs'].includes(name)) return res.writeHead(404).end();
  try { res.setHeader('content-type',name.endsWith('.mjs')?'text/javascript':'text/html'); res.end(await readFile(resolve(dir,name))); } catch { res.writeHead(500).end(); }
});
await new Promise(resolve => server.listen(0,'127.0.0.1',resolve));
const browser = await chromium.launch({executablePath:process.env.MORPH_CHROMIUM_PATH || undefined,args:['--use-gl=angle','--use-angle=swiftshader','--js-flags=--expose-gc']});
const data={kind:'exploratory-not-preregistered',conditions:{os:`${platform()} ${release()}`,cpu:cpus()[0]?.model,browser:browser.version(),viewport:'640x360, DPR 1',renderer:'SwiftShader',warmup:60,frames:300,runs:3,frame:'CPU time around scene.render and optional UI render; GPU completion excluded',allocation:'CDP sampled live JS allocations, sum of selfSize; not total allocation throughput',startup:'navigationStart to exampleReady; cache behavior is browser default'},sourceRevision:execFileSync('git',['rev-parse','HEAD'],{encoding:'utf8'}).trim(), sourceDirty:execFileSync('git',['status','--porcelain'],{encoding:'utf8'}).trim().length>0, measuredAt:new Date().toISOString(),groups:{}};
try {
 for (const [name,html,bundle] of [['morph','index.html','main.mjs'],['babylon','direct.html','direct.mjs']]) {
  const group={bundleBytes:(await stat(resolve(dir,bundle))).size,bundleSha256:createHash('sha256').update(await readFile(resolve(dir,bundle))).digest('hex'),runs:[]}; data.groups[name]=group;
  for(let run=0;run<3;run++) {
   const page=await browser.newPage({viewport:{width:640,height:360},deviceScaleFactor:1});
   await page.goto(`http://127.0.0.1:${server.address().port}/${html}`); await page.waitForFunction(()=>window.exampleReady!==undefined);
   const startupMs=await page.evaluate(()=>window.exampleReady);
   await page.evaluate(()=>{window.example.engine.stopRenderLoop(); for(let i=0;i<60;i++)window.example.renderFrame(); if(globalThis.gc)gc();});
   const cdp=await page.context().newCDPSession(page);
   await cdp.send('HeapProfiler.startSampling',{samplingInterval:16384});
   const times=await page.evaluate(()=>{const a=[];for(let i=0;i<300;i++){const s=performance.now();window.example.renderFrame();a.push(performance.now()-s);}return a;});
   const {profile}=await cdp.send('HeapProfiler.stopSampling');
   function total(node){return node.selfSize+(node.children||[]).reduce((n,c)=>n+total(c),0);}
   group.runs.push({startupMs,frameMs:times,sampledLiveBytes:total(profile.head)});
   await page.close();
  }
 }
 await writeFile(resolve(dir,'exploratory.json'),JSON.stringify(data,null,2));
 console.log(JSON.stringify(data.groups, (key,value)=>key==='frameMs'?{p50:[...value].sort((a,b)=>a-b)[149],p95:[...value].sort((a,b)=>a-b)[284]}:value,2));
} finally {await browser.close(); server.closeAllConnections(); await new Promise(resolve=>server.close(resolve));}

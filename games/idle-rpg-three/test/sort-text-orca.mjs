import http from 'node:http';
import {execFile} from 'node:child_process';
import {promisify} from 'node:util';
import {readFile} from 'node:fs/promises';
import {fileURLToPath} from 'node:url';
import path from 'node:path';
import assert from 'node:assert/strict';
import {PNG} from 'pngjs';
const exec=promisify(execFile), root=path.resolve(path.dirname(fileURLToPath(import.meta.url)),'../../..');
const fixture=await readFile(new URL('./inventory-6.json',import.meta.url));const doc=JSON.parse(fixture);const baseline=JSON.parse(await readFile(new URL('./inventory-10.json',import.meta.url)));let activeDoc=baseline,revision=0;
const types={'.js':'text/javascript','.mjs':'text/javascript','.html':'text/html','.css':'text/css','.json':'application/json','.png':'image/png','.ttf':'font/ttf'};
const server=http.createServer(async(req,res)=>{try{const u=new URL(req.url,'http://localhost');if(u.pathname==='/out/inventory.json'){res.writeHead(200,{'Content-Type':'application/json','Cache-Control':'no-store'});return res.end(JSON.stringify({...activeDoc,revision}))}const filename=path.resolve(root,'.'+decodeURIComponent(u.pathname));if(!filename.startsWith(root+path.sep))throw Error('invalid path');const resolved=u.pathname.endsWith('/')?path.join(filename,'index.html'):filename;let data=await readFile(resolved);if(process.env.INJECT_MISSING_SORT_LABELS==='1' && u.pathname==='/runtimes/threejs/renderer.js')data=Buffer.from(data.toString().replace('if (item.label) item.label.visible = mesh.visible;',"if (item.label) item.label.visible = mesh.visible && !node.events?.click?.startsWith('sort:');"));res.writeHead(200,{'Content-Type':types[path.extname(resolved)]||'application/octet-stream'});res.end(data)}catch{res.writeHead(404);res.end()}});
await new Promise(r=>server.listen(0,'127.0.0.1',r));const port=server.address().port;
const orca=async(...args)=>(await exec('orca',args,{cwd:root,maxBuffer:2_000_000})).stdout;
let page;
try {
 page=process.env.ORCA_TEST_PAGE; assert.ok(page,'ORCA_TEST_PAGE가 필요하다');
 await orca('goto','--page',page,'--url',`http://localhost:${port}/games/idle-rpg-three/`,'--json');
 await orca('viewport','--page',page,'--width','1280','--height','720','--json');
 for(let i=0;i<100;i++){const result=JSON.parse(await orca('eval','--page',page,'--expression',"Boolean(document.querySelector('#hud canvas'))",'--json'));if(result.result.result==='true')break;await new Promise(r=>setTimeout(r,100))}
 await orca('eval','--page',page,'--expression',"(()=>{let t=performance.now();const original=window.requestAnimationFrame;window.requestAnimationFrame=cb=>original(()=>{t+=100;cb(t)})})()",'--json');
 await new Promise(r=>setTimeout(r,8000));
 await orca('keypress','--page',page,'--key','i','--json');
 for(let i=0;i<30;i++){const ready=JSON.parse(await orca('eval','--page',page,'--expression',"document.querySelector('#inventory-view > div')?.textContent || ''",'--json'));if(String(ready.result.result).includes('갱신'))break;await new Promise(r=>setTimeout(r,100))}
 for(let i=0;i<6;i++){activeDoc=i%2===0?doc:baseline;revision++;await new Promise(r=>setTimeout(r,650))}
 activeDoc=doc;revision++;await new Promise(r=>setTimeout(r,1000));
 const boxes=JSON.parse(JSON.parse(await orca('eval','--page',page,'--expression',`JSON.stringify((()=>{const el=document.querySelector('#inventory-view canvas'),r=el.getBoundingClientRect(),v=${JSON.stringify(doc.viewport)},nodes=${JSON.stringify((function find(n,x=0,y=0){x+=n.layout.x;y+=n.layout.y;return [...(n.events?.click?.startsWith('sort:')?[{event:n.events.click,x,y,w:n.layout.width,h:n.layout.height}]:[]),...(n.children||[]).flatMap(c=>find(c,x,y))]})(doc.root))};const scale=Math.min(r.width/v.width,r.height/v.height),x=r.left+(r.width-v.width*scale)/2,y=r.top+(r.height-v.height*scale)/2;return nodes.map(n=>({event:n.event,x:x+n.x*scale,y:y+n.y*scale,w:n.w*scale,h:n.h*scale}))})())`,'--json')).result.result);
 assert.equal(boxes.length,3);for(const b of boxes)assert.ok(Number.isFinite(b.x)&&b.w>0,JSON.stringify(boxes));console.log('버튼 영역',boxes);const target=boxes.find(b=>b.event==='sort:rarity');
 await orca('eval','--page',page,'--expression',"window.__sortEvents=[]; window.addEventListener('uil-event',e=>window.__sortEvents.push(e.detail))",'--json');
 const iterations=Number(process.env.SORT_TEST_CLICKS || 30);
 for(let i=0;i<=iterations;i++){
  if(i){revision++;await orca('mouse','click','--page',page,'--x',String(Math.round(target.x+target.w/2)),'--y',String(Math.round(target.y+target.h/2)),'--json');await new Promise(r=>setTimeout(r,700));const count=JSON.parse(await orca('eval','--page',page,'--expression',"window.__sortEvents.filter(e=>e?.event==='sort:rarity').length",'--json'));assert.equal(Number(count.result.result),i,`정렬 이벤트 ${i}회 수신 실패`)}
  const result=await orca('screenshot','--page',page), match=result.match(/Screenshot saved to (.+?) \(png\)/);assert.ok(match,result);
  const png=PNG.sync.read(await readFile(match[1]));
  for(const b of boxes){let hits=0;for(let y=Math.floor(b.y);y<Math.floor(b.y+b.h);y++)for(let x=Math.floor(b.x);x<Math.floor(b.x+b.w);x++){const p=(y*png.width+x)*4;if(png.data[p]>220&&png.data[p+1]>220&&png.data[p+2]>220)hits++}assert.ok(hits>=8,`클릭 ${i}, ${b.event}: 텍스트 픽셀 ${hits}개 (${match[1]})`)}
  console.log(`클릭 ${i}: 텍스트 유지`);
 }
} finally {server.close();}

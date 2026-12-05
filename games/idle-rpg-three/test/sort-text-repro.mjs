import { chromium } from 'playwright';
import { readFile } from 'node:fs/promises';
import { spawn } from 'node:child_process';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root=path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../..');
const fixture=await readFile(new URL('./inventory-6.json',import.meta.url),'utf8');
const doc=JSON.parse(fixture);
const port=18765;
const server=spawn('python3',['-m','http.server',String(port),'--bind','127.0.0.1'],{cwd:root,stdio:'ignore'});
const executablePath=process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE;
let browser;
try {
  for(let i=0;i<100;i++){try{if((await fetch(`http://127.0.0.1:${port}/`)).ok)break}catch{}await new Promise(r=>setTimeout(r,100))}
  browser=await chromium.launch({headless:true,...(executablePath?{executablePath}:{}),args:['--use-angle=swiftshader']});
  const page=await browser.newPage({viewport:{width:1280,height:720},deviceScaleFactor:1});
  await page.addInitScript(() => { const original=window.requestAnimationFrame; let clock=0; window.requestAnimationFrame=callback=>original(()=>{clock+=100;callback(clock)}); });
  await page.route('**/out/inventory.json',route=>route.fulfill({status:200,contentType:'application/json',body:fixture}));
  if (process.env.INJECT_MISSING_SORT_LABELS === '1') await page.route('**/runtimes/threejs/renderer.js', async route => { const response=await route.fetch(); const source=await response.text(); await route.fulfill({response,body:source.replace('if (item.label) item.label.visible = mesh.visible;', "if (item.label) item.label.visible = mesh.visible && !node.events?.click?.startsWith('sort:');")}); });
  page.on('pageerror', error=>console.error('PAGE ERROR:',error));
  await page.goto(`http://127.0.0.1:${port}/games/idle-rpg-three/`);
  await page.waitForSelector('#hud canvas');
  await page.keyboard.press('i');
  await page.waitForSelector('#inventory.open canvas');
  await page.waitForTimeout(8000);
  function find(node,x=0,y=0) {
    x+=node.layout.x;y+=node.layout.y;
    return [...(node.events?.click?.startsWith('sort:')?[{event:node.events.click,x,y,w:node.layout.width,h:node.layout.height}]:[]),...(node.children||[]).flatMap(n=>find(n,x,y))];
  }
  const nodes=find(doc.root);assert.equal(nodes.length,3);
  const boxes=await page.locator('#inventory-view canvas').evaluate((el,{nodes,viewport})=>{
    const r=el.getBoundingClientRect(), scale=Math.min(r.width/viewport.width,r.height/viewport.height);
    const x=r.left+(r.width-viewport.width*scale)/2,y=r.top+(r.height-viewport.height*scale)/2;
    return nodes.map(n=>({event:n.event,x:x+n.x*scale,y:y+n.y*scale,w:n.w*scale,h:n.h*scale}));
  },{nodes,viewport:doc.viewport});
  async function check(iteration) {
    const data=(await page.screenshot()).toString('base64');
    const counts=await page.evaluate(async ({data,boxes})=>{
      const image=new Image();image.src='data:image/png;base64,'+data;await image.decode();
      const c=document.createElement('canvas');c.width=image.width;c.height=image.height;const g=c.getContext('2d');g.drawImage(image,0,0);
      return boxes.map(b=>{const x=Math.floor(b.x),y=Math.floor(b.y),w=Math.floor(b.w),h=Math.floor(b.h);let hits=0;const pixels=g.getImageData(x,y,w,h).data;for(let i=0;i<pixels.length;i+=4)if(pixels[i]>220&&pixels[i+1]>220&&pixels[i+2]>220)hits++;return hits});
    },{data,boxes});
    for(let i=0;i<boxes.length;i++)assert.ok(counts[i]>=8,`클릭 ${iteration}, ${boxes[i].event}: 텍스트 픽셀 ${counts[i]}개`);
  }
  await page.evaluate(() => { window.__sortEvents=[]; window.addEventListener('uil-event', e => window.__sortEvents.push(e.detail)); });
  await check(0);
  const target=boxes.find(b=>b.event==='sort:rarity');
  for(let i=1;i<=30;i++){await page.mouse.click(target.x+target.w/2,target.y+target.h/2);await page.waitForTimeout(120);assert.equal(await page.evaluate(() => window.__sortEvents.filter(e => e?.event === 'sort:rarity').length),i, `정렬 이벤트 ${i}회 수신 실패`);await check(i)}
  console.log('정렬 30회: 모든 버튼 텍스트 유지');
} finally {await browser?.close();server.kill()}

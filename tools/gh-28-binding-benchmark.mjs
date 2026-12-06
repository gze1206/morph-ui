import {performance} from 'node:perf_hooks';
import {writeFileSync} from 'node:fs';
import {buildUil} from '../runtimes/threejs/builder.js';
const children = Array.from({length:100},(_,i)=>({id:`n${i}`,kind:'panel',layout:{x:0,y:0,width:10,height:10},bind:{width:`key${i}`},children:[]}));
const document = {version:1,name:'benchmark',viewport:{width:100,height:100},root:{id:'root',kind:'panel',layout:{x:0,y:0,width:100,height:100},children}};
const analysis = children.map(node => [node.bind.width,node.id,'width']);
function run(mode) {
  const start = performance.now();
  const ui = buildUil(document,mode === 'on' ? {bindingAnalysis:analysis} : {});
  const prepared = performance.now();
  ui.updateState({key50:0.5},['key50']);
  const updated = performance.now();
  const width = ui.getObjectByUilId('n50').scale.x;
  ui.dispose();
  if (width !== 5) throw new Error('state mismatch');
  return {prepareMs:prepared-start,updateCpuMs:updated-prepared};
}
for (let i=0;i<10;i++) { run('off'); run('on'); }
const samples=[];
for (let block=0;block<30;block++) {
  const order = block % 2 ? ['on','off'] : ['off','on'];
  for (const [position,mode] of order.entries()) samples.push({block,position,mode,...run(mode)});
}
writeFileSync(process.argv[2], JSON.stringify({startedUtc:process.env.MORPH_BENCH_START, node:process.version, platform:process.platform, arch:process.arch, samples},null,2)+'\n');

import {performance} from 'node:perf_hooks';
import {readFileSync, writeFileSync} from 'node:fs';
import {createHash} from 'node:crypto';
import {cpus, platform, release} from 'node:os';
import {buildUil} from '../runtimes/threejs/builder.js';
const plan = readFileSync('docs/benchmarks/gh-29/plan.md');
const planId = createHash('sha256').update(plan).digest('hex');
const node = (id, children=[]) => ({id, kind:'panel', layout:{x:0,y:0,width:10,height:10}, style:{background:'#12345680'}, children});
const doc = {version:1,name:'sharing',viewport:{width:100,height:100},root:node('root',Array.from({length:100}, (_,i)=>node(`root/${i}`)))};
const sample = on => {const start=performance.now(); const ui=buildUil(doc,{shareStaticBackgrounds:on}); const duration=performance.now()-start; ui.dispose(); return duration;};
for (let i=0;i<10;i++) {sample(false);sample(true);}
const startedAt = new Date().toISOString();
const samples=[];
for (let block=0;block<30;block++) for (const on of (block%2 ? [true,false] : [false,true])) samples.push({block,group:on?'on':'off',ms:sample(on)});
writeFileSync(process.argv[2],JSON.stringify({planId,startedAt,environment:{platform:platform(),release:release(),cpu:cpus()[0].model,node:process.version},samples},null,2)+'\n');

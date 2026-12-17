import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {resolve} from 'node:path';
const dll='tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';
const rules={primary:'frame-ms',guards:[{metric:'prepare-ms',statistic:'p50'},{metric:'first-draw-ms',statistic:'p95'}],validTarget:30,floorMs:0.01,gainShare:0.05,guardShare:0.1,warmupPolicy:60,warmupShare:0.05,trendShare:0.25,trendFloorMs:0.01,tailIterations:10,sideCostCapMs:16.7,maxAttemptsFloor:48,attemptMargin:1.25};
const hash='a'.repeat(64);
const plan={schema:'gh164-fsharp-pilot-v1',seriesId:'fsharp-test',generator:{sha256:hash,runtime:'11.0'},source:{commit:'b'.repeat(40),clean:true},browser:{revision:'1194',platform:'win32-x64',sha256:hash,version:'1'},collector:{id:'measurement-collector-v1',sha256:hash},playwright:{package:'Microsoft.Playwright',version:'1.56.0'},inputs:[{path:'input',sha256:hash}],groups:['pass-off','pass-on','manual-optimized'],metrics:['prepare-ms','first-draw-ms','frame-ms'].map(name=>({name,unit:'ms',direction:'lower-is-better'})),cache:'warm',warmup:60,attempts:1,rules,environment:{os:'os',cpu:'cpu'}};
function run(input){return spawnSync('dotnet',[dll,'pilot-plan-validate'],{input,encoding:'utf8',timeout:30000});}
function reject(input){const r=run(input);assert.equal(r.status,1,r.stderr);assert.equal(r.stdout,'');assert.equal(r.stderr,'invalid-input\n');}
test('new pilot schema accepts valid boundaries and rejects invalid fields',()=>{
 for(const [warmup,attempts] of [[60,1],[1000,4096]]) {const r=run(JSON.stringify({...plan,warmup,attempts}));assert.equal(r.status,0,r.stderr);assert.equal(r.stdout,'true\n');}
 const mutations=[p=>delete p.schema,p=>p.extra=true,p=>p.generator.extra=1,p=>p.generator.sha256='A'.repeat(64),p=>p.generator.runtime='',p=>p.seriesId='bad',p=>p.source.clean=false,p=>p.source.commit='z'.repeat(40),p=>p.browser.version='',p=>p.browser.revision='1193',p=>p.browser.platform='unknown',p=>p.browser.path=resolve('browser'),p=>p.collector.id='other',p=>p.collector.path=resolve('collector'),p=>p.collector.sha256='bad',p=>p.playwright.version='1.56.1',p=>p.inputs=[],p=>p.inputs.push({...p.inputs[0]}),p=>p.groups.reverse(),p=>p.metrics[0].unit='s',p=>p.cache='cold',p=>p.warmup=59,p=>p.warmup=1001,p=>p.attempts=0,p=>p.attempts=4097,p=>p.attempts=1.5,p=>p.rules.primary='other',p=>p.rules.guards[0].extra=1,p=>p.environment.cpu='',p=>p.environment.os=null];
 for(const mutate of mutations){const p=structuredClone(plan);mutate(p);reject(JSON.stringify(p));}
 for(const key of Object.keys(plan)) {const p=structuredClone(plan);delete p[key];reject(JSON.stringify(p));}
 for(const key of ['generator','source','browser','collector','playwright','environment']) {
   for(const child of Object.keys(plan[key])) {const p=structuredClone(plan);delete p[key][child];reject(JSON.stringify(p));}
   const p=structuredClone(plan);p[key].unknown=true;reject(JSON.stringify(p));
 }
 for(const key of ['inputs','groups','metrics']) {const p=structuredClone(plan);p[key]=null;reject(JSON.stringify(p));}
 for(const key of ['path','sha256']) {const p=structuredClone(plan);delete p.inputs[0][key];reject(JSON.stringify(p));}
 for(const key of ['name','unit','direction']) {const p=structuredClone(plan);delete p.metrics[0][key];reject(JSON.stringify(p));}
 for(const key of Object.keys(rules)) {const p=structuredClone(plan);delete p.rules[key];reject(JSON.stringify(p));}
 const leaves=(v,path=[])=>Object.entries(v).flatMap(([k,x])=>x!==null&&typeof x==='object'&&!Array.isArray(x)?leaves(x,[...path,k]):[[...path,k]]);
 for(const path of leaves(plan)) {const p=structuredClone(plan);let target=p;for(const key of path.slice(0,-1)) target=target[key];target[path.at(-1)]=null;reject(JSON.stringify(p));}
 for(const key of ['inputs','metrics']) {const p=structuredClone(plan);p[key][0].unknown=true;reject(JSON.stringify(p));}
 {const p=structuredClone(plan);p.rules.guards[1].unknown=true;reject(JSON.stringify(p));}
 {const p=structuredClone(plan);p.inputs=Array.from({length:4097},(_,i)=>({path:String(i),sha256:hash}));reject(JSON.stringify(p));}
 for(const value of [null,[],true,3,'x']) reject(JSON.stringify(value));
 reject(JSON.stringify(plan).replace('"schema":','"schema":"x","schema":'));
 reject(JSON.stringify(plan).replace('"runtime":','"runtim\\u0065":"x","runtime":'));
 reject(JSON.stringify(plan).replace('"os":','"o\\u0073":"x","os":'));
 reject(JSON.stringify(plan).replace('"os":','"OS":"x","os":'));
 reject(JSON.stringify(plan).replace('"os":','"\u00f8":"x","os":'));
 reject(JSON.stringify(plan).replace('"metric":"prepare-ms"','"metric":"prepare-ms","metric":"prepare-ms"'));
 for(const depth of [255,256]) {
   const input=JSON.stringify({...plan,extra:'['.repeat(depth)+'0'+']'.repeat(depth)}).replace(/"extra":"(\[+0\]+)"/,'"extra":$1');
   const parsed=spawnSync('dotnet',[dll,'stringify'],{input,encoding:'utf8',timeout:30000});
   assert.equal(parsed.status,depth===255?0:1,parsed.stderr);
   if(depth===256) assert.equal(parsed.stderr,'depth-limit\n');
   reject(input);
 }
 for(const key of ['inputs','metrics']) for(const field of Object.keys(plan[key][0])) {const p=structuredClone(plan);p[key][0][field]=null;reject(JSON.stringify(p));}
 for(const field of ['metric','statistic']) {const p=structuredClone(plan);p.rules.guards[0][field]=null;reject(JSON.stringify(p));}
 {const p=structuredClone(plan);p.environment.os='운영체제';reject(JSON.stringify(p));}
 for(const field of ['os','cpu']) for(const value of ['prefix:/tmp/private','prefix%253A%252Ftmp','path\\secret']) {const p=structuredClone(plan);p.environment[field]=value;reject(JSON.stringify(p));}
 reject('{');
 reject(Buffer.from([0xff]));
 reject(Buffer.concat([Buffer.from([0xef,0xbb,0xbf]),Buffer.from(JSON.stringify(plan))]));
});

test('plan numbers retain exact decimal values',()=>{
 const json=JSON.stringify(plan);
 for(const [from,to] of [['"warmup":60','"warmup":60.0000000000000001'],['"attempts":1','"attempts":1.00000000000000001'],['"validTarget":30','"validTarget":30.0000000000000001'],['"floorMs":0.01','"floorMs":0.01000000000000000001']]) reject(json.replace(from,to));
 for(const [from,to] of [['"warmup":60','"warmup":6.0e1'],['"warmup":60','"warmup":1e2'],['"validTarget":30','"validTarget":3e1'],['"floorMs":0.01','"floorMs":1e-2']]) {const r=run(json.replace(from,to));assert.equal(r.status,0,r.stderr);assert.equal(r.stdout,'true\n');}
 for(const token of ['1e999999999999999999999999','1e-999999999999999999999999','59.99999999999999999999']) reject(json.replace('"warmup":60',`"warmup":${token}`));
});

test('GH-164 AC-2 v2 registers Node and JS Playwright without paths',()=>{
 const v2={...structuredClone(plan),schema:'gh164-fsharp-pilot-v2',node:{version:'22.11.0',platform:'win32-x64',sha256:hash},jsPlaywright:{version:'1.56.1',sha256:hash}};
 const accepted=run(JSON.stringify(v2));assert.equal(accepted.status,0,accepted.stderr);
 for(const mutate of [p=>delete p.node,p=>delete p.jsPlaywright,p=>p.node.path='C:/Users/private/node.exe',p=>p.node.version='v22.11.0',p=>p.node.platform='other',p=>p.node.sha256='A'.repeat(64),p=>p.jsPlaywright.path='/home/private/index.mjs',p=>p.jsPlaywright.version='1.56.1/private',p=>p.jsPlaywright.sha256='bad']) {const p=structuredClone(v2);mutate(p);reject(JSON.stringify(p));}
});

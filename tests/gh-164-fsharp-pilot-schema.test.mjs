import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
const dll='tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';
const rules={primary:'frame-ms',guards:[{metric:'prepare-ms',statistic:'p50'},{metric:'first-draw-ms',statistic:'p95'}],validTarget:30,floorMs:0.01,gainShare:0.05,guardShare:0.1,warmupPolicy:60,warmupShare:0.05,trendShare:0.25,trendFloorMs:0.01,tailIterations:10,sideCostCapMs:16.7,maxAttemptsFloor:48,attemptMargin:1.25};
const hash='a'.repeat(64);
const plan={schema:'gh164-fsharp-pilot-v1',seriesId:'fsharp-test',generator:{sha256:hash,runtime:'11.0'},source:{commit:'b'.repeat(40),clean:true},browser:{path:'/browser',sha256:hash,version:'1'},collector:{path:'/collector',sha256:hash},playwright:{package:'Microsoft.Playwright',version:'1.56.0'},inputs:[{path:'input',sha256:hash}],groups:['pass-off','pass-on','manual-optimized'],metrics:['prepare-ms','first-draw-ms','frame-ms'].map(name=>({name,unit:'ms',direction:'lower-is-better'})),cache:'warm',warmup:60,attempts:1,rules,environment:{os:'os',cpu:'cpu'}};
function run(input){return spawnSync('dotnet',[dll,'pilot-plan-validate'],{input,encoding:'utf8',timeout:30000});}
function reject(input){const r=run(input);assert.equal(r.status,1,r.stderr);assert.equal(r.stdout,'');assert.equal(r.stderr,'invalid-input\n');}
test('new pilot schema accepts valid boundaries and rejects invalid fields',()=>{
 for(const [warmup,attempts] of [[60,1],[1000,4096]]) {const r=run(JSON.stringify({...plan,warmup,attempts}));assert.equal(r.status,0,r.stderr);assert.equal(r.stdout,'true\n');}
 const mutations=[p=>delete p.schema,p=>p.extra=true,p=>p.generator.extra=1,p=>p.generator.sha256='A'.repeat(64),p=>p.generator.runtime='',p=>p.seriesId='bad',p=>p.source.clean=false,p=>p.source.commit='z'.repeat(40),p=>p.browser.version='',p=>p.browser.path='',p=>p.collector.sha256='bad',p=>p.playwright.version='1.56.1',p=>p.inputs=[],p=>p.inputs.push({...p.inputs[0]}),p=>p.groups.reverse(),p=>p.metrics[0].unit='s',p=>p.cache='cold',p=>p.warmup=59,p=>p.warmup=1001,p=>p.attempts=0,p=>p.attempts=4097,p=>p.attempts=1.5,p=>p.rules.primary='other',p=>p.rules.guards[0].extra=1,p=>p.environment.cpu='',p=>p.environment.os=null];
 for(const mutate of mutations){const p=structuredClone(plan);mutate(p);reject(JSON.stringify(p));}
 reject(JSON.stringify(plan).replace('"schema":','"schema":"x","schema":'));
 reject(JSON.stringify(plan).replace('"runtime":','"runtim\\u0065":"x","runtime":'));
 reject('{');
});

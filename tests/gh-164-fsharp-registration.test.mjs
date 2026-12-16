import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {resolve} from 'node:path';
const dll='tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll', h='a'.repeat(64), commit='b'.repeat(40);
const rules={primary:'frame-ms',guards:[{metric:'prepare-ms',statistic:'p50'},{metric:'first-draw-ms',statistic:'p95'}],validTarget:30,floorMs:0.01,gainShare:0.05,guardShare:0.1,warmupPolicy:60,warmupShare:0.05,trendShare:0.25,trendFloorMs:0.01,tailIterations:10,sideCostCapMs:16.7,maxAttemptsFloor:48,attemptMargin:1.25};
const plan={schema:'gh164-fsharp-pilot-v1',seriesId:'fsharp-test',generator:{sha256:h,runtime:'11.0'},source:{commit,clean:true},browser:{path:resolve('browser'),sha256:h,version:'1'},collector:{path:resolve('collector'),sha256:h},playwright:{package:'Microsoft.Playwright',version:'1.56.0'},inputs:[{path:'input',sha256:h}],groups:['pass-off','pass-on','manual-optimized'],metrics:['prepare-ms','first-draw-ms','frame-ms'].map(name=>({name,unit:'ms',direction:'lower-is-better'})),cache:'warm',warmup:60,attempts:1,rules,environment:{os:'os',cpu:'cpu'}};
const bytes=Buffer.from(JSON.stringify(plan)+'\n'), id=createHash('sha256').update(bytes).digest('hex');
const planUrl=`https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/plan.json`,recordUrl='https://github.com/gze1206/morph-ui/pull/123#issuecomment-456';
const freeze={planId:id,commit,planUrl,recordUrl,timestamp:'2026-12-11T00:00:00Z'}, start={planId:id,timestamp:'2026-12-11T00:00:01Z'};
const comment={id:456,html_url:recordUrl,issue_url:'https://api.github.com/repos/gze1206/morph-ui/issues/123',created_at:freeze.timestamp,updated_at:freeze.timestamp,author_association:'OWNER',body:`${id}\n${planUrl}`};
const contents={type:'file',path:'docs/benchmarks/gh-51/plan.json',encoding:'base64',content:bytes.toString('base64')};
const commentPath='repos/gze1206/morph-ui/issues/comments/456',contentsPath=`repos/gze1206/morph-ui/contents/docs/benchmarks/gh-51/plan.json?ref=${commit}`;
const input={planBase64:bytes.toString('base64'),freeze,start,responses:{[commentPath]:comment,[contentsPath]:contents}};
function run(v){return spawnSync('dotnet',[dll,'pilot-registration-fixture'],{input:JSON.stringify(v),encoding:'utf8',timeout:30000});}
function reject(v){const r=run(v);assert.equal(r.status,1,r.stderr);assert.equal(r.stdout,'');assert.equal(r.stderr,'invalid-input\n');}
test('injected registration requires exact authenticated evidence',()=>{
 const ok=run(input);assert.equal(ok.status,0,ok.stderr);assert.equal(ok.stdout,'true\n');
 const changes=[x=>delete x.responses[commentPath],x=>delete x.responses[contentsPath],x=>x.responses[contentsPath].content=Buffer.from('tampered').toString('base64'),x=>x.responses[contentsPath].path='other',x=>x.responses[contentsPath].encoding='none',x=>x.responses[commentPath].author_association='CONTRIBUTOR',x=>x.responses[commentPath].id=457,x=>x.responses[commentPath].issue_url+='4',x=>x.responses[commentPath].updated_at='2026-12-11T00:00:02Z',x=>x.responses[commentPath].body=planUrl,x=>x.responses[commentPath].body=id,x=>x.responses[commentPath].body+=`\n${'c'.repeat(64)}`,x=>x.responses[commentPath].body+=`\n${planUrl.replace('plan.json','other.json')}`,x=>x.start.timestamp=x.freeze.timestamp,x=>x.freeze.planId='0'.repeat(64),x=>x.freeze.extra=true];
 changes.push(x=>x.responses[commentPath]=null,x=>x.responses[contentsPath]='malformed',x=>x.responses[contentsPath].content='@',x=>x.responses[contentsPath].type='dir',x=>x.responses[commentPath].body=`${id}0\n${planUrl}`,x=>x.responses[commentPath].html_url=recordUrl+'x',x=>x.responses[commentPath].created_at='2026-12-11T00:00:02Z',x=>x.freeze.timestamp='2026-12-12T00:00:00Z',x=>x.freeze.planUrl+='?x=1',x=>x.start.planId='0'.repeat(64),x=>x.start.extra=true,x=>x.planBase64=Buffer.from('{}').toString('base64'));
 changes.push(x=>x.responses[commentPath].body+=`\n${planUrl.replace('github.com','GitHub.com').replace('plan.json','other.json')}`);
 for(const change of changes){const x=structuredClone(input);change(x);reject(x);}
 for(const role of ['MEMBER','COLLABORATOR']) {const x=structuredClone(input);x.responses[commentPath].author_association=role;assert.equal(run(x).status,0);}
});

test('HTTP lookup fails closed on status, pagination, size, timeout and truncation',()=>{
 const fixture={...input,http:{status:200,link:'',mode:'ok'}};
 const call=x=>spawnSync('dotnet',[dll,'pilot-registration-http-fixture'],{input:JSON.stringify(x),encoding:'utf8',timeout:30000,env:{...process.env,GH_HOST:'evil.invalid'}});
 const valid=call(fixture);assert.equal(valid.status,0,valid.stderr);assert.equal(valid.stdout,'true\n');
 for(const http of [{status:401},{status:302},{status:200,link:'<https://api.github.com/next>; rel="next"'},{status:200,mode:'truncated'},{status:200,mode:'oversize'},{status:200,mode:'oversize-stream'},{status:200,mode:'timeout'}]) {
   const r=call({...fixture,http:{status:200,link:'',mode:'ok',...http}});assert.equal(r.status,1,r.stderr);assert.equal(r.stdout,'');assert.equal(r.stderr,'invalid-input\n');
 }
});

test('new series requires a separate per-platform approval and matching observation',()=>{
 const host='c'.repeat(64),browserDll='d'.repeat(64),platform='win32-x64';
 const approval={version:1,entries:[],fsharpSeries:[{planId:id,sourceCommit:commit,platforms:{[platform]:{measurementHost:host,measurementBrowser:browserDll}}}]};
 const fixture={...input,approval,platform,hostSha256:host,browserSha256:browserDll,observation:{version:'1',sha256:h,playwright:'1.56.0'}};
 const call=x=>spawnSync('dotnet',[dll,'pilot-series-fixture'],{input:JSON.stringify(x),encoding:'utf8',timeout:30000});
 const ok=call(fixture);assert.equal(ok.status,0,ok.stderr);assert.equal(ok.stdout,'true\n');
 const missing=structuredClone(fixture);missing.approval.fsharpSeries=[];
 const refused=call(missing);assert.equal(refused.status,1);assert.equal(refused.stdout,'');assert.equal(refused.stderr,'unapproved-implementation\n');
 for(const mutate of [x=>x.approval.fsharpSeries[0].sourceCommit='e'.repeat(40),x=>x.hostSha256='e'.repeat(64),x=>x.browserSha256='e'.repeat(64),x=>x.approval.fsharpSeries.push(structuredClone(x.approval.fsharpSeries[0]))]) {
  const x=structuredClone(fixture);mutate(x);const r=call(x);assert.equal(r.status,1);assert.equal(r.stdout,'');assert.equal(r.stderr,'unapproved-implementation\n');
 }
 for(const mutate of [x=>x.observation.version='wrong',x=>x.observation.sha256='e'.repeat(64),x=>x.observation.playwright='1.56.1',x=>x.responses[commentPath].body='unregistered']) {
  const x=structuredClone(fixture);mutate(x);const r=call(x);assert.equal(r.status,1);assert.equal(r.stdout,'');assert.equal(r.stderr,'invalid-input\n');
 }
});

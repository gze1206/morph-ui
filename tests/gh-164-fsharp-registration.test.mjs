import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync,execFileSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {resolve,join} from 'node:path';
import {mkdtempSync,mkdirSync,copyFileSync,writeFileSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
const dll='tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll', h='a'.repeat(64), commit='b'.repeat(40);
const collectorBytes=Buffer.from('local collector fixture'), collectorHash=createHash('sha256').update(collectorBytes).digest('hex');
const rules={primary:'frame-ms',guards:[{metric:'prepare-ms',statistic:'p50'},{metric:'first-draw-ms',statistic:'p95'}],validTarget:30,floorMs:0.01,gainShare:0.05,guardShare:0.1,warmupPolicy:60,warmupShare:0.05,trendShare:0.25,trendFloorMs:0.01,tailIterations:10,sideCostCapMs:16.7,maxAttemptsFloor:48,attemptMargin:1.25};
const plan={schema:'gh164-fsharp-pilot-v1',seriesId:'fsharp-test',generator:{sha256:h,runtime:'11.0'},source:{commit,clean:true},browser:{revision:'1194',platform:'win32-x64',sha256:h,version:'1'},collector:{id:'measurement-collector-v1',sha256:collectorHash},playwright:{package:'Microsoft.Playwright',version:'1.56.0'},inputs:[{path:'input',sha256:h}],groups:['pass-off','pass-on','manual-optimized'],metrics:['prepare-ms','first-draw-ms','frame-ms'].map(name=>({name,unit:'ms',direction:'lower-is-better'})),cache:'warm',warmup:60,attempts:1,rules,environment:{os:'os',cpu:'cpu'}};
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

test('registration rejects a private path even in a valid legacy-shaped plan',()=>{
 const changed=structuredClone(plan);changed.collector={path:resolve('collector'),sha256:h};changed.environment.cpu='C:/Users/Alice/private';
 const raw=Buffer.from(JSON.stringify(changed)+'\n'),hash=createHash('sha256').update(raw).digest('hex');
 const x=structuredClone(input);x.planBase64=raw.toString('base64');x.freeze.planId=hash;x.start.planId=hash;x.responses[contentsPath].content=raw.toString('base64');x.responses[commentPath].body=`${hash}\n${planUrl}`;reject(x);
});

test('public registration rejects absolute and private paths anywhere in the plan',()=>{
 const variants=[p=>p.inputs[0].path='C:/Users/Alice/private.json',p=>p.inputs[0].path='/tmp/public.json',p=>p.inputs[0].path='../private.json',p=>p.environment.cpu='C:/Users/Alice/private',p=>p.environment.os='/tmp/file',p=>p.collector.id='C:/Users/Alice/collector'];
 for(const mutate of variants){
  const changed=structuredClone(plan);mutate(changed);const raw=Buffer.from(JSON.stringify(changed)+'\n'),hash=createHash('sha256').update(raw).digest('hex');
  const x=structuredClone(input);x.planBase64=raw.toString('base64');x.freeze.planId=hash;x.start.planId=hash;x.responses[contentsPath].content=raw.toString('base64');x.responses[commentPath].body=`${hash}\n${planUrl}`;reject(x);
 }
});

test('registration rejects absolute paths after punctuation and private paths in raw responses',()=>{
 for(const value of ['prefix:/tmp/private','prefix_/tmp/private','prefix-/tmp/private','prefix.//tmp/private','prefix(C:/work/file)','prefix=\\\\server\\share\\file','prefix%3A%2Ftmp%2Ffile']){
  const changed=structuredClone(plan);changed.environment.cpu=value;const raw=Buffer.from(JSON.stringify(changed)+'\n'),hash=createHash('sha256').update(raw).digest('hex');
  const x=structuredClone(input);x.planBase64=raw.toString('base64');x.freeze.planId=hash;x.start.planId=hash;x.responses[contentsPath].content=raw.toString('base64');x.responses[commentPath].body=`${hash}\n${planUrl}`;reject(x);
 }
});

test('registration rejects private paths in raw evidence',()=>{
 for(const mutate of [x=>x.responses[commentPath].body+='\nC:/Users/Alice/private',x=>x.responses[commentPath].extra='C:/Users/Alice/private',x=>x.responses[contentsPath].extra='/home/Alice/private']){
  const x=structuredClone(input);mutate(x);reject(x);
 }
});

test('registration evidence contains only verified fields, never untrusted extras',()=>{
 for(const leak of ['/tmp/secret','C:/work/secret','%2Ftmp%2Fsecret']){
  const x=structuredClone(input);x.responses[commentPath].extra=leak;
  const r=spawnSync('dotnet',[dll,'pilot-registration-evidence-fixture'],{input:JSON.stringify(x),encoding:'utf8',timeout:30000});
  assert.equal(r.status,0,r.stderr);const evidence=JSON.parse(r.stdout);
  assert.equal(evidence.planId,id);assert.equal(evidence.planUrl,planUrl);assert.equal(evidence.recordUrl,recordUrl);
  assert.equal(evidence.createdAt,freeze.timestamp);assert.equal(evidence.authorAssociation,'OWNER');
  assert.ok(!r.stdout.includes(leak));assert.equal('raw' in evidence,false);assert.equal('extra' in evidence,false);
 }
});

test('registration rejects multiply encoded absolute paths in any plan string',()=>{
 const changed=structuredClone(plan);changed.environment.cpu='prefix%253A%252Ftmp%252Fsecret';
 const raw=Buffer.from(JSON.stringify(changed)+'\n'),hash=createHash('sha256').update(raw).digest('hex');
 const x=structuredClone(input);x.planBase64=raw.toString('base64');x.freeze.planId=hash;x.start.planId=hash;x.responses[contentsPath].content=raw.toString('base64');x.responses[commentPath].body=`${hash}\n${planUrl}`;reject(x);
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
 const collectorDir=mkdtempSync(join(tmpdir(),'gh164-collector-')),collectorPath=join(collectorDir,'collector.mjs');writeFileSync(collectorPath,collectorBytes);
 const fixture={...input,approval,platform,hostSha256:host,browserSha256:browserDll,collectorPath,observation:{version:'1',sha256:h,playwright:'1.56.0'}};
 const call=x=>spawnSync('dotnet',[dll,'pilot-series-fixture'],{input:JSON.stringify(x),encoding:'utf8',timeout:30000});
 const ok=call(fixture);assert.equal(ok.status,0,ok.stderr);assert.equal(ok.stdout,'true\n');
 const missing=structuredClone(fixture);missing.approval.fsharpSeries=[];
 missing.approval.entries=[{planId:id,jsCommit:commit,fsharp:{[platform]:host}}];
 missing.responses={};
 const refused=call(missing);assert.equal(refused.status,1);assert.equal(refused.stdout,'');assert.equal(refused.stderr,'unapproved-implementation\n');
 for(const mutate of [x=>x.approval.fsharpSeries[0].sourceCommit='e'.repeat(40),x=>x.hostSha256='e'.repeat(64),x=>x.browserSha256='e'.repeat(64),x=>x.platform='linux-arm64',x=>x.approval.fsharpSeries.push(structuredClone(x.approval.fsharpSeries[0]))]) {
  const x=structuredClone(fixture);mutate(x);const r=call(x);assert.equal(r.status,1);assert.equal(r.stdout,'');assert.equal(r.stderr,'unapproved-implementation\n');
 }
 for(const mutate of [x=>x.observation.version='wrong',x=>x.observation.sha256='e'.repeat(64),x=>x.observation.playwright='1.56.1',x=>x.responses[commentPath].body='unregistered']) {
  const x=structuredClone(fixture);mutate(x);const r=call(x);assert.equal(r.status,1);assert.equal(r.stdout,'');assert.equal(r.stderr,'invalid-input\n');
 }
 const crossPlatform=structuredClone(fixture);crossPlatform.platform='linux-x64';crossPlatform.approval.fsharpSeries[0].platforms['linux-x64']={measurementHost:host,measurementBrowser:browserDll};
 const mismatch=call(crossPlatform);assert.equal(mismatch.status,1);assert.equal(mismatch.stdout,'');assert.equal(mismatch.stderr,'invalid-input\n');
 const badCollector=structuredClone(fixture);badCollector.collectorPath=join(collectorDir,'missing');const collectorResult=call(badCollector);assert.equal(collectorResult.status,1);assert.equal(collectorResult.stdout,'');assert.match(collectorResult.stderr,/^invalid-(?:input|raw-file)\n$/);
 writeFileSync(join(collectorDir,'wrong'),'different');const wrongCollector=structuredClone(fixture);wrongCollector.collectorPath=join(collectorDir,'wrong');const wrongResult=call(wrongCollector);assert.equal(wrongResult.status,1);assert.equal(wrongResult.stdout,'');assert.equal(wrongResult.stderr,'invalid-input\n');
 const duplicated=JSON.stringify(fixture).replace('"fsharpSeries":','"fsharpSeries":[],"fsharpSeries":');
 const r=spawnSync('dotnet',[dll,'pilot-series-fixture'],{input:duplicated,encoding:'utf8',timeout:30000});assert.equal(r.status,1);assert.equal(r.stdout,'');assert.equal(r.stderr,'unapproved-implementation\n');
 rmSync(collectorDir,{recursive:true,force:true});
});

test('public series checks committed approval before registration or observation', {timeout:120000},()=>{
 const root=mkdtempSync(join(tmpdir(),'gh164-series-')),data=mkdtempSync(join(tmpdir(),'gh164-series-data-'));
 const git=(...args)=>execFileSync('git',['-c','user.name=test','-c','user.email=test@example.invalid','-c','core.autocrlf=false',...args],{cwd:root,encoding:'utf8'}).trim();
 try {
  git('init','-q');mkdirSync(join(root,'tools','MeasurementHost'),{recursive:true});mkdirSync(join(root,'tools','MeasurementBrowser'),{recursive:true});
  writeFileSync(join(root,'tools','MeasurementHost','MeasurementHost.fsproj'),'source');writeFileSync(join(root,'tools','MeasurementBrowser','source'),'source');writeFileSync(join(root,'tools','gh51-warm-pilot.mjs'),'legacy');
  git('add','-A');git('commit','-qm','source');const sourceCommit=git('rev-parse','HEAD');
  const bindir=join(root,'.git','host');mkdirSync(bindir);for(const file of ['MeasurementHost.dll','MeasurementHost.deps.json','MeasurementHost.runtimeconfig.json','FSharp.Core.dll'])copyFileSync(resolve('tools/MeasurementHost/bin/Debug/net11.0',file),join(bindir,file));
  const host=join(bindir,'MeasurementHost.dll'),browserDll=join(bindir,'MeasurementBrowser.dll');writeFileSync(browserDll,'fixture browser assembly');
  const p=structuredClone(plan);p.source.commit=sourceCommit;p.browser.platform=`${process.platform}-${process.arch}`;const planBytes=Buffer.from(JSON.stringify(p)),planPath=join(data,'plan.json');writeFileSync(planPath,planBytes);
  const digest=x=>createHash('sha256').update(x).digest('hex');
  const planId=digest(planBytes),platform=`${process.platform}-${process.arch}`;
  const entry={planId,sourceCommit,platforms:{[platform]:{measurementHost:digest(readFileSync(host)),measurementBrowser:digest(readFileSync(browserDll))}}};
  const map=join(root,'tools','measurement-host-approvals.json'), missing=join(data,'missing.json');
  const setMap=series=>{writeFileSync(map,JSON.stringify({version:1,entries:[],fsharpSeries:series}));git('add',map);git('commit','-qm','approval');};
  const call=()=>spawnSync('dotnet',[host,'pilot-series-check',planPath,missing,missing,browserDll,join(data,'local-browser'),join(data,'local-collector')],{cwd:root,encoding:'utf8',timeout:30000});
  const rejected=()=>{const r=call();assert.equal(r.status,1,r.stderr);assert.equal(r.stdout,'');assert.equal(r.stderr,'unapproved-implementation\n');};
  rejected();setMap([]);rejected();
  writeFileSync(map,JSON.stringify({version:1,entries:[],fsharpSeries:[entry]}));rejected();git('checkout','--','tools/measurement-host-approvals.json');
  setMap([{...entry,sourceCommit:'0'.repeat(40)}]);rejected();
  setMap([{...entry,platforms:{[platform]:{...entry.platforms[platform],measurementHost:'0'.repeat(64)}}}]);rejected();
  setMap([entry]);const approved=call();assert.equal(approved.status,1);assert.equal(approved.stdout,'');assert.equal(approved.stderr,'invalid-raw-file\n');
  writeFileSync(browserDll,'changed browser assembly');rejected();writeFileSync(browserDll,'fixture browser assembly');
  writeFileSync(join(root,'tools','gh51-warm-pilot.mjs'),'changed legacy source');git('add','-A');git('commit','-qm','legacy source');
  const independent=call();assert.equal(independent.status,1);assert.equal(independent.stderr,'invalid-raw-file\n');
  writeFileSync(join(root,'tools','MeasurementBrowser','source'),'changed');git('add','-A');git('commit','-qm','changed source');
  setMap([]);rejected();setMap([entry]);const changed=call();assert.equal(changed.status,1);assert.equal(changed.stderr,'invalid-input\n');
 } finally {rmSync(root,{recursive:true,force:true});rmSync(data,{recursive:true,force:true});}
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';

const hash = 'a'.repeat(64);
const metric = name => ({name, unit:'ms', direction:'lower-is-better'});
const plan = {
  schema:'gh164-fsharp-formal-v1', generator:{sha256:hash,runtime:'11.0'},
  source:{commit:'b'.repeat(40),clean:true}, browser:{revision:'1194',platform:'win32-x64',sha256:hash,version:'1'},
  collector:{id:'measurement-collector-v1',sha256:hash}, playwright:{package:'Microsoft.Playwright',version:'1.56.0'},
  node:{version:'22.11.0',platform:'win32-x64',sha256:hash}, jsPlaywright:{version:'1.56.1',sha256:hash},
  inputs:[{path:'input',sha256:hash}], environment:{os:'os',cpu:'cpu'},
  formal:{target:{engine:'threejs',workload:'wrappers',stage:'display'}, groups:['pass-off','pass-on','manual-optimized'],
    metrics:[metric('frame-ms'),metric('prepare-ms')], timeoutMs:1000,
    series:[{cache:'cold',warmup:0,validTarget:30,maxAttempts:48}], runs:{count:2,minIntervalMinutes:0,ids:['formal-a','formal-b']},
    comparisons:[{kind:'contract',stage:'display',baseline:'pass-off',candidate:'pass-on',
      primary:{metric:'frame-ms',unit:'ms',direction:'lower-is-better',denominator:'none',thresholdUnit:'ms',workload:'wrappers',noise:{value:0.1,unit:'ms',method:'policy'},minimumGain:0.2,maxRegression:0.1,statistic:'p50'},
      guardrails:[{metric:'prepare-ms',unit:'ms',direction:'lower-is-better',denominator:'baseline',thresholdUnit:'%',zeroDenominator:'defer',noise:{value:1,unit:'%',method:'policy'},maxRegression:2,statistic:'p95'}],
      sideCost:{metric:'read-parse-ms',unit:'ms',group:'pass-on',statistic:'p50',cap:16.7,method:'policy',cache:'cold'}}],
    validity:'gh51-formal-v1', conformance:{status:'passed',evidence:[{ref:'evidence.json',sha256:hash}]},
    rationale:{pilot:[{ref:'pilot.json',sha256:hash}],warmup:'policy',p95:'policy'},
    decision:{target:{tfm:'browser-esm',hostRuntime:'runtime-1'},affectedTargets:[{tfm:'browser-esm',hostRuntime:'runtime-1'}],series:['cold']}}
};
const run = input => spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-plan-validate'],{input,encoding:'utf8'});
// GH-164 AC-2: formal v1 validates its independently registered schema.
test('formal v1 accepts a complete plan and rejects unknown and duplicate keys',()=>{
  const valid = JSON.stringify(plan);
  const result = run(valid);
  assert.equal(result.status,0,result.stderr);
  assert.equal(result.stdout,'true\n');
  const variants = [valid.replace('"schema":','"schema":"x","schema":'), valid.replace('"schema":','"schem\\u0061":"x","schema":')];
  for (const mutate of [p=>p.extra=true,p=>p.formal.extra=true,p=>p.formal.comparisons[0].primary.extra=true,p=>p.inputs[0].path='C:/Users/private',p=>p.formal.series[0].warmup=1,p=>p.formal.runs.ids[1]='formal-a']) {
    const p=structuredClone(plan); mutate(p); variants.push(JSON.stringify(p));
  }
  for (const input of variants) { const rejected=run(input); assert.equal(rejected.status,1); assert.equal(rejected.stdout,''); assert.equal(rejected.stderr,'invalid-input\n'); }
});

test('GH-164 AC-2 formal generator preserves exact plan numbers and writes once', async ()=>{
  const {mkdtempSync,readFileSync,rmSync} = await import('node:fs');
  const {tmpdir} = await import('node:os');
  const {join} = await import('node:path');
  const dir=mkdtempSync(join(tmpdir(),'formal-plan-'));
  const path=join(dir,'plan.json');
  try {
    const facts={commit:'b'.repeat(40),hostHash:hash,runtime:'11.0',browser:{version:'1.0',sha256:hash,playwright:'1.56.0'},platform:'win32-x64',collectorHash:hash,inputs:[{path:'input',sha256:hash}],os:'os',cpu:'cpu',node:plan.node,jsPlaywright:plan.jsPlaywright};
    const input=JSON.stringify({request:{formal:plan.formal},facts}).replace('"minIntervalMinutes":0','"minIntervalMinutes":0.000000000000000000001');
    const create=()=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-plan-create-fixture',path],{input,encoding:'utf8'});
    const created=create(); assert.equal(created.status,0,created.stderr);
    const output=readFileSync(path,'utf8'); assert.ok(output.includes('0.000000000000000000001')); assert.equal(run(output).status,0);
    assert.equal(create().status,1); assert.equal(readFileSync(path,'utf8'),output);
  } finally { rmSync(dir,{recursive:true,force:true}); }
});


test('GH-164 AC-2 rejects schema, relationship, decimal and privacy violations',()=>{
 const invalid=[
  p=>p.formal.target.extra=1,p=>p.formal.metrics[0].extra=1,p=>p.formal.series[0].extra=1,
  p=>p.formal.runs.extra=1,p=>p.formal.comparisons[0].extra=1,p=>p.formal.comparisons[0].primary.noise.extra=1,
  p=>p.formal.comparisons[0].guardrails[0].extra=1,p=>p.formal.comparisons[0].sideCost.extra=1,
  p=>p.formal.conformance.extra=1,p=>p.formal.conformance.evidence[0].extra=1,p=>p.formal.rationale.extra=1,
  p=>p.formal.rationale.pilot[0].extra=1,p=>p.formal.decision.extra=1,p=>p.formal.decision.target.extra=1,
  p=>p.formal.target.workload='unknown',p=>p.formal.groups[0]=p.formal.groups[1],p=>p.formal.metrics[1].name='frame-ms',
  p=>p.formal.series[0].validTarget=49,p=>p.formal.runs.count=1,p=>p.formal.runs.ids[0]='invalid',
  p=>p.formal.comparisons[0].baseline='pass-on',p=>delete p.formal.comparisons[0].stage,
  p=>p.formal.comparisons[0].primary.statistic='p95',p=>p.formal.comparisons[0].primary.workload='hud',
  p=>p.formal.comparisons[0].primary.noise.unit='%',p=>p.formal.comparisons[0].primary.minimumGain=-1,
  p=>p.formal.comparisons[0].guardrails[0].zeroDenominator='allow',p=>p.formal.comparisons[0].guardrails[0].metric='frame-ms',
  p=>p.formal.comparisons[0].sideCost.cap=16.8,p=>p.formal.validity='other',p=>p.formal.conformance.evidence=[],
  p=>p.formal.rationale.pilot[0].ref='docs/benchmarks/gh-51/pilot-20261212w/summary.json',
  p=>p.formal.decision.affectedTargets=[],p=>p.formal.decision.series=['warm'],
  p=>p.formal.rationale.pilot[0].ref='/home/private/file',p=>p.formal.rationale.pilot[0].ref='private%2fpath',
  p=>p.formal.conformance.evidence[0].sha256='A'.repeat(64),p=>p.node.platform='linux-x64'
 ];
 for(const mutate of invalid) {const p=structuredClone(plan);mutate(p);const r=run(JSON.stringify(p));assert.equal(r.status,1,mutate.toString());assert.equal(r.stdout,'');assert.equal(r.stderr,'invalid-input\n');}
 const valid=JSON.stringify(plan);
 for(const input of [valid.replace('"timeoutMs":1000','"timeoutMs":1e3'),valid.replace('"cap":16.7','"cap":16.700000000000000001'),valid.replace('"value":0.1','"value":-0.00000000000000001'),valid.replace('"metric":"frame-ms"','"metric":"frame-ms","metr\\u0069c":"frame-ms"')]) assert.equal(run(input).status,1,input);
 for(const input of [valid.replace('"cap":16.7','"cap":167e-1'),valid.replace('"minIntervalMinutes":0','"minIntervalMinutes":1e-1000')]) assert.equal(run(input).status,0,input);
 const permutation=structuredClone(plan); permutation.formal.groups.reverse(); assert.equal(run(JSON.stringify(permutation)).status,0);
});

test('GH-164 AC-2 requires all nonoptional nested fields',()=>{
 const objects=[[],['generator'],['source'],['browser'],['collector'],['playwright'],['node'],['jsPlaywright'],['environment'],['inputs',0],['formal'],['formal','target'],['formal','metrics',0],['formal','series',0],['formal','runs'],['formal','comparisons',0],['formal','comparisons',0,'primary'],['formal','comparisons',0,'primary','noise'],['formal','comparisons',0,'guardrails',0],['formal','comparisons',0,'guardrails',0,'noise'],['formal','comparisons',0,'sideCost'],['formal','conformance'],['formal','conformance','evidence',0],['formal','rationale'],['formal','rationale','pilot',0],['formal','decision'],['formal','decision','target']];
 for(const path of objects){let source=plan;for(const k of path)source=source[k];for(const key of Object.keys(source)){
  if(path.join('.')==='formal.comparisons.0.primary' && key==='statistic') continue;
  const p=structuredClone(plan);let item=p;for(const k of path)item=item[k];delete item[key];
  assert.equal(run(JSON.stringify(p)).status,1,`${path.join('.')}.${key}`);
 }}
});

test('GH-164 AC-2 accepts manual and warm series with conditional fields',()=>{
 const p=structuredClone(plan);
 p.formal.series=[{cache:'warm',warmup:1,validTarget:1,maxAttempts:1}];
 p.formal.decision.series=['warm'];
 p.formal.comparisons[0].kind='pass'; delete p.formal.comparisons[0].stage;
 p.formal.comparisons[0].candidate='manual-optimized';
 p.formal.comparisons[0].sideCost={status:'not-applicable',reason:'manual'};
 delete p.formal.comparisons[0].primary.statistic;
 p.formal.conformance={status:'unverified',evidence:[]};
 assert.equal(run(JSON.stringify(p)).status,0);
 p.formal.comparisons[0].sideCost.extra=true;
 assert.equal(run(JSON.stringify(p)).status,1);
});

test('GH-164 AC-2 normal verification runs formal schema tests', async ()=>{
 const {readFileSync}=await import('node:fs');
 const verify=readFileSync('tools/verify.mjs','utf8');
 const group=verify.split('\n').find(line=>line.includes("run('F# pilot plan schema and registration'"));
 assert.ok(group?.includes('tests/gh-164-fsharp-formal-schema.test.mjs'));
});

test('GH-164 AC-2 comparison and decision conditional boundaries',()=>{
 const reject=p=>assert.equal(run(JSON.stringify(p)).status,1);
 for(const mutate of [
  p=>p.formal.comparisons[0].guardrails=[],
  p=>p.formal.comparisons[0].guardrails.push(structuredClone(p.formal.comparisons[0].guardrails[0])),
  p=>p.formal.comparisons[0].primary.zeroDenominator='defer',
  p=>delete p.formal.comparisons[0].guardrails[0].zeroDenominator,
  p=>p.formal.comparisons[0].kind='pass',p=>p.formal.comparisons[0].kind='code',
  p=>p.formal.decision.affectedTargets.push(structuredClone(p.formal.decision.target)),
  p=>p.formal.decision.series.push('cold'),p=>p.formal.timeoutMs=0,p=>p.formal.timeoutMs=120001,
  p=>p.formal.series[0].maxAttempts=10001,p=>p.formal.runs.minIntervalMinutes=-1
 ]){const p=structuredClone(plan);mutate(p);reject(p);}
 for(const n of [1,120000]){const p=structuredClone(plan);p.formal.timeoutMs=n;assert.equal(run(JSON.stringify(p)).status,0);}
 for(const kind of ['pass','code']){const p=structuredClone(plan);p.formal.comparisons[0].kind=kind;delete p.formal.comparisons[0].stage;assert.equal(run(JSON.stringify(p)).status,0);}
});

test('GH-164 AC-2 public formal generator checks real provenance and output safety',{skip:!process.env.GH164_BROWSER,timeout:180000},async()=>{
 const {mkdtempSync,rmSync,mkdirSync,copyFileSync,cpSync,writeFileSync,readFileSync,existsSync,symlinkSync,renameSync}=await import('node:fs');
 const {tmpdir}=await import('node:os');
 const {join,resolve,dirname}=await import('node:path');
 const {createHash}=await import('node:crypto');
 const dir=mkdtempSync(join(tmpdir(),'gh164-public-')),root=join(dir,'repo');mkdirSync(root);
 const git=(...args)=>{const r=spawnSync('git',args,{cwd:root,encoding:'utf8'});assert.equal(r.status,0,r.stderr);return r.stdout.trim();};
 try {
  git('init','-q');git('config','user.name','test');git('config','user.email','test@example.invalid');
  for(const path of ['tools/MeasurementHost/MeasurementHost.fsproj','runtimes/threejs/gh51-browser-runner.mjs','tests/fixtures/phase2/wrappers.json','tests/fixtures/phase2/replay.json','runtimes/threejs/vendor/three.module.min.js']){
   const dest=join(root,path);mkdirSync(dirname(dest),{recursive:true});copyFileSync(resolve(path),dest);
  }
  git('add','.');git('commit','-qm','fixture');
  for(const project of ['MeasurementHost','MeasurementBrowser']){
   const dest=join(root,'tools',project,'bin','Debug','net11.0');mkdirSync(dest,{recursive:true});cpSync(resolve('tools',project,'bin','Debug','net11.0'),dest,{recursive:true});
  }
  writeFileSync(join(root,'.git','info','exclude'),'bin/\n');
  const packageDir=join(dir,'package');mkdirSync(packageDir);writeFileSync(join(packageDir,'index.mjs'),'export {};\n');writeFileSync(join(packageDir,'package.json'),JSON.stringify({name:'playwright-core',version:'1.56.1'}));
  const requestPath=join(dir,'request.json'),output=join(dir,'plan.json');
  const base={formal:plan.formal,inputPaths:['tests/fixtures/phase2/wrappers.json','tests/fixtures/phase2/replay.json'],browserPath:resolve(process.env.GH164_BROWSER),collectorPath:join(root,'runtimes/threejs/gh51-browser-runner.mjs'),nodePath:process.execPath,jsPlaywrightPath:join(packageDir,'index.mjs')};
  const call=(request,path=output)=>{writeFileSync(requestPath,JSON.stringify(request));return spawnSync('dotnet',[join(root,'tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll'),'formal-plan-create',requestPath,path],{cwd:root,encoding:'utf8',timeout:90000});};
  const ok=call(base);assert.equal(ok.status,0,ok.stderr);assert.equal(ok.stdout,'');assert.equal(ok.stderr,'');
  const bytes=readFileSync(output),generated=JSON.parse(bytes),digest=p=>createHash('sha256').update(readFileSync(p)).digest('hex');
  assert.deepEqual(generated.inputs,base.inputPaths.map(path=>({path,sha256:digest(join(root,path))})));
  assert.equal(generated.source.commit,git('rev-parse','HEAD'));assert.ok(!bytes.toString().includes(dir));assert.ok(bytes.toString().endsWith('\n'));
  const linked=join(root,'linked-input');
  symlinkSync(join(root,'tests/fixtures/phase2'),linked,process.platform==='win32'?'junction':'dir');
  writeFileSync(join(root,'.git','info','exclude'),'bin/\nlinked-input\n');
  const linkedRequest=structuredClone(base);linkedRequest.inputPaths=['linked-input/wrappers.json'];
  const linkedOutput=join(dir,'linked.json'),linkedResult=call(linkedRequest,linkedOutput);
  assert.equal(linkedResult.status,1);assert.equal(linkedResult.stdout,'');assert.equal(linkedResult.stderr,'invalid-input\n');assert.equal(existsSync(linkedOutput),false);
  const repeat=call(base);assert.equal(repeat.status,1);assert.equal(repeat.stdout,'');assert.equal(repeat.stderr,'invalid-input\n');assert.deepEqual(readFileSync(output),bytes);
  // The observed Node executable runs after the first input hashes and before their recheck.
  const proxyDir=join(dir,'node-proxy');mkdirSync(proxyDir);
  writeFileSync(join(proxyDir,'proxy.csproj'),'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><UseAppHost>true</UseAppHost></PropertyGroup></Project>');
  writeFileSync(join(proxyDir,'Program.cs'),`using System; using System.IO; class Program { static void Main() { var p = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "input-path")); File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "invoked"), "yes"); if (File.Exists(Path.Combine(AppContext.BaseDirectory, "mutate"))) File.AppendAllText(p, " "); Console.Write(${JSON.stringify(JSON.stringify({version:process.versions.node,platform:`${process.platform}-${process.arch}`}))}); } }`);
  const built=spawnSync('dotnet',['build',join(proxyDir,'proxy.csproj'),'--nologo'],{cwd:proxyDir,encoding:'utf8',timeout:90000});assert.equal(built.status,0,built.stdout+built.stderr);
  const proxyBin=join(proxyDir,'bin/Debug/net11.0'),proxy=join(proxyBin,process.platform==='win32'?'proxy.exe':'proxy');
  const changingPath=join(root,base.inputPaths[0]),original=readFileSync(changingPath),changingOutput=join(dir,'changing.json');
  writeFileSync(join(proxyBin,'input-path'),changingPath);
  const changingRequest={...base,nodePath:proxy};
  const control=call(changingRequest,join(dir,'unchanged.json'));assert.equal(control.status,0,control.stderr);assert.deepEqual(readFileSync(changingPath),original);
  writeFileSync(join(proxyBin,'mutate'),'yes');
  const changed=call(changingRequest,changingOutput);
  assert.equal(existsSync(join(proxyBin,'invoked')),true);assert.notDeepEqual(readFileSync(changingPath),original);
  writeFileSync(changingPath,original);
  assert.equal(changed.status,1);assert.equal(changed.stdout,'');assert.equal(changed.stderr,'invalid-input\n');assert.equal(existsSync(changingOutput),false);
  if(process.env.GH164_BASE_DLL){
   const host=join(root,'tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll');
   const hostBytes=readFileSync(host),oldBytes=readFileSync(process.env.GH164_BASE_DLL);
   const pilotRequest={seriesId:'fsharp-test',warmup:60,attempts:1,browserPath:base.browserPath,collectorPath:base.collectorPath,nodePath:base.nodePath,jsPlaywrightPath:base.jsPlaywrightPath};
   const pilot=(tag,bytes,request)=>{writeFileSync(host,bytes);writeFileSync(requestPath,JSON.stringify(request));return spawnSync('dotnet',[host,'pilot-plan-create',requestPath,join(dir,tag)],{cwd:root,encoding:'utf8',timeout:90000});};
   const old=pilot('old.json',oldBytes,pilotRequest),current=pilot('current.json',hostBytes,pilotRequest);
   assert.equal(old.status,0,old.stderr);assert.deepEqual([current.status,current.stdout,current.stderr],[old.status,old.stdout,old.stderr]);
   const normalize=path=>readFileSync(path,'utf8').replace(/(\"sha256\": ")[0-9a-f]{64}(\",)/,'$1<host-hash>$2');
   assert.equal(normalize(join(dir,'old.json')),normalize(join(dir,'current.json')));
   const bad={...pilotRequest,unexpected:true};const oldBad=pilot('bad-old.json',oldBytes,bad),newBad=pilot('bad-new.json',hostBytes,bad);
   assert.deepEqual([newBad.status,newBad.stdout,newBad.stderr],[oldBad.status,oldBad.stdout,oldBad.stderr]);
   const fixtureDir=join(root,'tests/fixtures/phase2'),realFixtureDir=join(dir,'real-phase2');
   renameSync(fixtureDir,realFixtureDir);symlinkSync(realFixtureDir,fixtureDir,process.platform==='win32'?'junction':'dir');
   assert.equal(git('status','--porcelain=v1','--untracked-files=all'),'');
   const oldLink=pilot('old-link.json',oldBytes,pilotRequest),newLink=pilot('new-link.json',hostBytes,pilotRequest);
   assert.equal(oldLink.status,0,oldLink.stderr);assert.equal(newLink.status,0,newLink.stderr);
   assert.deepEqual([newLink.status,newLink.stdout,newLink.stderr],[oldLink.status,oldLink.stdout,oldLink.stderr]);
   assert.equal(normalize(join(dir,'old-link.json')),normalize(join(dir,'new-link.json')));
   rmSync(fixtureDir);renameSync(realFixtureDir,fixtureDir);
   writeFileSync(host,hostBytes);
  }
  for(const mutate of [x=>x.extra=true,x=>x.inputPaths.push(x.inputPaths[0]),x=>x.inputPaths=['../secret'],x=>delete x.browserPath]){
   const changed=structuredClone(base);mutate(changed);const dest=join(dir,`bad-${Math.random()}.json`),r=call(changed,dest);assert.equal(r.status,1);assert.equal(r.stdout,'');assert.equal(r.stderr,'invalid-input\n');assert.equal(existsSync(dest),false);
  }
 } finally {rmSync(dir,{recursive:true,force:true});}
});

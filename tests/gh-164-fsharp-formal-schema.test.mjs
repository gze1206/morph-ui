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

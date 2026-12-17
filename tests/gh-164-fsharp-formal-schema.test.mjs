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
    const facts={commit:'b'.repeat(40),hostHash:hash,runtime:'11.0',browser:{version:'1',sha256:hash,playwright:'1.56.0'},platform:'win32-x64',collectorHash:hash,inputs:[{path:'input',sha256:hash}],os:'os',cpu:'cpu',node:plan.node,jsPlaywright:plan.jsPlaywright};
    const input=JSON.stringify({request:{formal:plan.formal},facts}).replace('"minIntervalMinutes":0','"minIntervalMinutes":0.000000000000000000001');
    const create=()=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','formal-plan-create-fixture',path],{input,encoding:'utf8'});
    const created=create(); assert.equal(created.status,0,created.stderr);
    const output=readFileSync(path,'utf8'); assert.ok(output.includes('0.000000000000000000001')); assert.equal(run(output).status,0);
    assert.equal(create().status,1); assert.equal(readFileSync(path,'utf8'),output);
  } finally { rmSync(dir,{recursive:true,force:true}); }
});

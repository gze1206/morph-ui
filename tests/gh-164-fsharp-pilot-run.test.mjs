import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync} from 'node:fs';
import {createHash} from 'node:crypto';
import {join} from 'node:path';
import {tmpdir} from 'node:os';

const dll = 'tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';
const hash = 'a'.repeat(64);
const request = {seriesId:'fsharp-test', warmup:60, attempts:1};
const facts = {commit:'b'.repeat(40),hostHash:hash,runtime:'11.0.0',browser:{version:'141.0.7390.37',sha256:hash,playwright:'1.56.0'},platform:'win32-x64',collectorHash:hash,inputs:[{path:'tests/fixtures/phase2/wrappers.json',sha256:hash}],os:'Windows',cpu:'x64',node:{version:'22.11.0',platform:'win32-x64',sha256:hash},jsPlaywright:{version:'1.56.1',sha256:hash}};

test('GH-164 AC-4 pilot-plan-run rejects an unapproved v2 plan without output', () => {
  const dir = mkdtempSync(join(tmpdir(), 'gh164-run-'));
  try {
    const plan = join(dir, 'plan.json');
    const made = spawnSync('dotnet', [dll, 'pilot-plan-create-fixture', plan], {input:JSON.stringify({request,facts}),encoding:'utf8'});
    assert.equal(made.status, 0, made.stderr);
    assert.equal(JSON.parse(readFileSync(plan, 'utf8')).schema, 'gh164-fsharp-pilot-v2');
    const run = spawnSync('dotnet', [dll,'pilot-plan-run',plan,'unused-freeze','unused-start','unused-browser-dll','unused-browser','unused-collector','unused-node','unused-playwright','unused-output'], {encoding:'utf8'});
    assert.equal(run.status, 1);
    assert.equal(run.stdout, '');
    assert.equal(run.stderr, 'unapproved-implementation\n');
  } finally { rmSync(dir, {recursive:true,force:true}); }
});

test('GH-164 AC-4 pilot runtime provenance matches the registered node and Playwright', () => {
  const dir = mkdtempSync(join(tmpdir(), 'gh164-runtime-'));
  try {
    const entry = join(dir, 'index.mjs');
    writeFileSync(entry, 'export {};\n');
    writeFileSync(join(dir, 'package.json'), JSON.stringify({name:'playwright-core', version:'1.56.1'}));
    const digest = path => createHash('sha256').update(readFileSync(path)).digest('hex');
    const runtime = {node:{version:process.versions.node,platform:`${process.platform}-${process.arch}`,sha256:digest(process.execPath)},jsPlaywright:{version:'1.56.1',sha256:digest(entry)}};
    const invoke = value => spawnSync('dotnet', [dll,'pilot-runtime-fixture',process.execPath,entry], {input:JSON.stringify(value),encoding:'utf8',env:{...process.env,NODE_OPTIONS:'--require=nonexistent-injection'}});
    const ok = invoke(runtime);
    assert.equal(ok.status, 0, ok.stderr);
    assert.equal(ok.stdout, 'true\n');
    for (const mutate of [x=>x.node.sha256=hash, x=>x.node.version='0.0.0', x=>x.jsPlaywright.sha256=hash, x=>x.jsPlaywright.version='0.0.0']) {
      const bad = structuredClone(runtime); mutate(bad);
      const result = invoke(bad);
      assert.equal(result.status, 1);
      assert.equal(result.stdout, '');
    }
  } finally { rmSync(dir, {recursive:true,force:true}); }
});

test('GH-164 AC-4 private paths never appear in pilot errors or evidence', () => {
  const dir = mkdtempSync(join(tmpdir(), 'private-user-'));
  try {
    const entry = join(dir, 'index.mjs');
    writeFileSync(entry, 'export {};\n');
    writeFileSync(join(dir, 'package.json'), JSON.stringify({name:'playwright-core',version:'1.56.1'}));
    const runtime = {node:{version:process.versions.node,platform:`${process.platform}-${process.arch}`,sha256:hash},jsPlaywright:{version:'1.56.1',sha256:hash}};
    const invoke = (args, input) => spawnSync('dotnet',[dll,...args],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    const cases = [
      invoke(['pilot-runtime-fixture',join(dir,'secret-missing-node.exe'),entry],runtime),
      invoke(['pilot-runtime-fixture',process.execPath,join(dir,'missing','index.mjs')],runtime),
      invoke(['pilot-plan-run',join(dir,'secret-plan.json'),'freeze','start','browser-dll','browser','collector','node','playwright',join(dir,'evidence.json')],{}),
      invoke(['pilot-plan-create-fixture',join(dir,'missing-private-directory','evidence.json')],{request,facts}),
      invoke(['pilot-plan-create-fixture',dir],{request,facts}),
    ];
    for (const result of cases) {
      assert.equal(result.status,1);
      assert.equal(result.stdout,'');
      assert.match(result.stderr,/^(invalid-input|invalid-raw-file)\n$/);
      assert.doesNotMatch(result.stderr,/private-user|secret|evidence\.json/i);
    }
    assert.equal(existsSync(join(dir,'evidence.json')),false);
    assert.equal(existsSync(join(dir,'missing-private-directory','evidence.json')),false);
    assert.equal(readFileSync(entry,'utf8'),'export {};\n');
  } finally { rmSync(dir,{recursive:true,force:true}); }
});

test('GH-164 AC-4 pilot child refuses execution when cleanup is unavailable', () => {
  const dir = mkdtempSync(join(tmpdir(), 'gh164-child-'));
  try {
    const script = join(dir, 'child.mjs');
    writeFileSync(script, 'console.log(JSON.stringify({node:process.env.NODE_TEST_INJECTION ?? null,ld:process.env.LD_TEST_INJECTION ?? null,dyld:process.env.DYLD_TEST_INJECTION ?? null}));\n');
    const run = spawnSync('dotnet', [dll,'pilot-child-fixture',process.execPath,script], {encoding:'utf8',timeout:30000,env:{...process.env,NODE_TEST_INJECTION:'secret',LD_TEST_INJECTION:'secret',DYLD_TEST_INJECTION:'secret'}});
    assert.equal(run.status, 1);
    assert.equal(run.stdout, '');
    assert.equal(run.stderr, 'cleanup-unconfirmed\n');
  } finally { rmSync(dir, {recursive:true,force:true}); }
});

test('GH-164 AC-4 pilot cleanup terminates surviving grandchildren', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'gh164-tree-'));
  try {
    const script = join(dir, 'child.mjs');
    writeFileSync(script, "import {spawn} from 'node:child_process'; const child = spawn(process.execPath, ['-e', 'setTimeout(()=>{},15000)'], {stdio:'ignore'}); console.log(JSON.stringify({pid:child.pid})); child.unref();\n");
    const run = spawnSync('dotnet', [dll,'pilot-cleanup-fixture',process.execPath,script], {encoding:'utf8',timeout:30000});
    assert.equal(run.status, 0, run.stderr);
    const {pid} = JSON.parse(run.stdout);
    let alive = true;
    for (let n = 0; n < 40 && alive; n++) {
      try { process.kill(pid, 0); } catch (error) { if (error.code === 'ESRCH') alive = false; else throw error; }
      if (alive) await new Promise(resolve => setTimeout(resolve, 50));
    }
    assert.equal(alive, false, 'grandchild remained alive after cleanup');
  } finally { rmSync(dir, {recursive:true,force:true}); }
});

test('GH-164 AC-4 pilot collector timeout has an explicit error', () => {
  const dir = mkdtempSync(join(tmpdir(), 'gh164-timeout-'));
  try {
    const script = join(dir, 'wait.mjs');
    writeFileSync(script, 'setTimeout(()=>{},15000);\n');
    const run = spawnSync('dotnet', [dll,'pilot-timeout-fixture',process.execPath,script], {encoding:'utf8',timeout:30000});
    assert.equal(run.status,1);
    assert.equal(run.stderr,'collector-timeout\n');
    assert.equal(run.stdout,'');
  } finally { rmSync(dir,{recursive:true,force:true}); }
});

test('GH-164 AC-4 pilot child environment uses an allowlist', () => {
  const dir = mkdtempSync(join(tmpdir(), 'gh164-env-'));
  try {
    const script = join(dir, 'env.mjs');
    writeFileSync(script, "console.log(JSON.stringify(['NODE_TEST_INJECTION','LD_TEST_INJECTION','DYLD_TEST_INJECTION','PRIVATE_INJECTION'].map(k=>process.env[k] ?? null)));\n");
    const env = {...process.env,NODE_TEST_INJECTION:'x',LD_TEST_INJECTION:'x',DYLD_TEST_INJECTION:'x',PRIVATE_INJECTION:'x'};
    const run = spawnSync('dotnet',[dll,'pilot-cleanup-fixture',process.execPath,script],{encoding:'utf8',env,timeout:30000});
    assert.equal(run.status,0,run.stderr);
    assert.deepEqual(JSON.parse(run.stdout),[null,null,null,null]);
  } finally { rmSync(dir,{recursive:true,force:true}); }
});

test('GH-164 AC-4 pilot evidence reconstructs only allowed fields', () => {
  const value = {planId:hash, group:'pass-off', metrics:{'prepare-ms':1,'first-draw-ms':2,'frame-ms':3}, rawResponse:'C:/Users/private/raw', username:'private'};
  const run = spawnSync('dotnet', [dll,'pilot-evidence-fixture'], {input:JSON.stringify(value),encoding:'utf8'});
  assert.equal(run.status, 0, run.stderr);
  assert.deepEqual(JSON.parse(run.stdout), {kind:'pilot',planId:hash,group:'pass-off',metrics:{'prepare-ms':1,'first-draw-ms':2,'frame-ms':3}});
  assert.doesNotMatch(run.stdout, /private|rawResponse|username/);
});

test('GH-164 AC-4 injected pilot runs a collector and emits only allowed evidence', () => {
  const dir = mkdtempSync(join(tmpdir(), 'gh164-measure-'));
  try {
    const planPath = join(dir, 'plan.json'), script = join(dir, 'collector.mjs');
    writeFileSync(script, "const group=process.argv[5]; console.log(JSON.stringify({group,browser:'141.0.7390.37',sourceCommit:'b'.repeat(40),sourceClean:true,metrics:{'prepare-ms':1,'first-draw-ms':2,'frame-ms':3},secret:'C:/Users/private'}));\n");
    const f = {...structuredClone(facts),platform:`${process.platform}-${process.arch}`,node:{version:process.versions.node,platform:`${process.platform}-${process.arch}`,sha256:hash},jsPlaywright:{version:'1.56.1',sha256:hash}};
    assert.equal(spawnSync('dotnet',[dll,'pilot-plan-create-fixture',planPath],{input:JSON.stringify({request,facts:f}),encoding:'utf8'}).status,0);
    const bytes = readFileSync(planPath), planId = createHash('sha256').update(bytes).digest('hex');
    const entry = {planId,sourceCommit:f.commit,node:f.node,jsPlaywright:f.jsPlaywright,platforms:{[f.platform]:{measurementHost:hash,measurementBrowser:hash}}};
    const input = {planBase64:bytes.toString('base64'),approval:{version:1,entries:[],fsharpSeries:[entry]},platform:f.platform,hostSha256:hash,browserSha256:hash};
    const run = spawnSync('dotnet',[dll,'pilot-measure-fixture',process.execPath,script],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(run.status,0,run.stderr);
    const output = JSON.parse(run.stdout);
    assert.equal(output.kind,'pilot');
    assert.equal(output.planId,planId);
    assert.equal(output.samples.length,3);
    assert.doesNotMatch(run.stdout,/private|secret/);
    writeFileSync(script, "console.log(JSON.stringify({group:process.argv[5],browser:'0.0.0',sourceCommit:'b'.repeat(40),sourceClean:true,metrics:{'prepare-ms':1,'first-draw-ms':2,'frame-ms':3}}));\n");
    const badSource = spawnSync('dotnet',[dll,'pilot-measure-fixture',process.execPath,script],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(badSource.status,1);
    assert.equal(badSource.stdout,'');
    input.approval.fsharpSeries = [];
    const rejected = spawnSync('dotnet',[dll,'pilot-measure-fixture',process.execPath,script],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(rejected.stderr,'unapproved-implementation\n');
    assert.equal(rejected.stdout,'');
  } finally { rmSync(dir,{recursive:true,force:true}); }
});

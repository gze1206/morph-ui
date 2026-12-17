import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync, readFileSync, rmSync} from 'node:fs';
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

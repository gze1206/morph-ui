import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {execFileSync,spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
const paths=['tools/gh51-warm-pilot.mjs','tools/summarize-gh51-warm-pilot.mjs','tools/gh51-summary.mjs','tools/phase2-benchmark.mjs','tools/gh51-public.mjs'];
const run=value=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','historical-source',process.cwd()],{input:JSON.stringify(value),encoding:'utf8',timeout:30000});
const sha=b=>createHash('sha256').update(b).digest('hex');
for(const name of ['pilot-2026-12-12-warm.json','pilot-2026-12-12-warm60.json']) test(`GH-164 AC-6 historical source bytes and approval link ${name}`,()=>{
 const plan=readFileSync(`docs/benchmarks/gh-51/${name}`), commit=JSON.parse(plan).fixed.source.commit;
 const archived=Object.fromEntries(paths.map(p=>[p,execFileSync('git',['show',`${commit}:${p}`]).toString('base64')]));
 const input={planBase64:plan.toString('base64'),archived};
 const ok=run(input);assert.equal(ok.status,0,ok.stderr);const output=JSON.parse(ok.stdout);assert.equal(output.planId,sha(plan));assert.equal(output.sourceCommit,commit);
 for(const path of paths)assert.equal(output.files[path],sha(Buffer.from(archived[path],'base64')));
 const changed=structuredClone(input);changed.archived[paths[0]]=Buffer.from('changed').toString('base64');
 const bad=run(changed);assert.equal(bad.status,1);assert.equal(bad.stdout,'');
 const missing=structuredClone(input);delete missing.archived[paths[0]];assert.equal(run(missing).status,1);
 const altered=structuredClone(input);const edited=JSON.parse(plan);edited.fixed.source.commit='0'.repeat(40);altered.planBase64=Buffer.from(JSON.stringify(edited)).toString('base64');assert.equal(run(altered).status,1);
});

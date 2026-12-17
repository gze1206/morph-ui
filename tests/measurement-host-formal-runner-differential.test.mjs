import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtemp, rm, writeFile, readFile} from 'node:fs/promises';
import {join} from 'node:path';
import {tmpdir} from 'node:os';
import {fakeRun, fixedSection, formalPlan, registration} from './formal-runner-js-fixture.mjs';
import {decideGh51FormalCandidates} from '../tools/gh51-formal-summary.mjs';

for (const path of ['tests/formal-runner-stop-red.test.fsx', 'tests/formal-runner-completion-red.test.fsx']) {
  test(`GH-164 pure regression ${path}`, () => {
    const result = spawnSync('dotnet', ['fsi', path], {encoding:'utf8', timeout:60000});
    assert.equal(result.status, 0, result.stdout + result.stderr);
  });
}

test('GH-164 actual JS stop and resume transitions', {timeout:60000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'formal-diff-'));
  try {
    const fsharp = spawnSync('dotnet', ['fsi','tests/formal-runner-diff.test.fsx'], {encoding:'utf8',timeout:60000});
    assert.equal(fsharp.status,0,fsharp.stderr);
    const reference=JSON.parse(fsharp.stdout);
    const jsStops=[];
    const jsRestoredStops=[];
    const reasonCode = reason => {
      const codes = {'process cleanup not confirmed':'cleanup-unconfirmed', 'fixed source, inputs or external files changed':'fixed-input-changed', 'public check failed':'private-evidence'};
      assert.ok(Object.hasOwn(codes,reason), `unexpected JS stop reason: ${reason}`);
      return codes[reason];
    };
    const check = async () => ({applied:true});
    const cases = [
      {name:'cleanup', options:{control:(_,g)=>g==='pass-off'?{status:'timeout', exitCode:null, treeCleanup:'unverified'}:{}}},
      {name:'fixed', options:{plan:{fixed:fixedSection},fixedProbe:{check,recheck:async()=>({source:'clean',inputs:'changed',external:'unchanged'})}}},
      {name:'public', options:{publicCheck:true,privacy:{home:'Q:\\Users\\private-person',user:'private-person'},control:(_,g)=>g==='pass-on'?{stderrBase64:Buffer.from('Q:\\Users\\private-person\\x').toString('base64')}: {}}},
    ];
    for (const c of cases) {
      const outputDir=join(root,c.name);
      const first=await fakeRun(root,{...c.options,outputDir});
      assert.match(first.result.stopped.reason,new RegExp(c.name));
      const expectedReason=reasonCode(first.result.stopped.reason);
      jsStops.push(expectedReason);
      const calls=[];
      const again=await fakeRun(root,{...c.options,outputDir,calls});
      assert.equal(reasonCode(again.result.stopped.reason),expectedReason); assert.equal(calls.length,0);
      await rm(join(outputDir,'run.stopped.json'));
      const restored=await fakeRun(root,{...c.options,outputDir,calls});
      assert.equal(reasonCode(restored.result.stopped.reason),expectedReason);
      jsRestoredStops.push(reasonCode(restored.result.stopped.reason)); assert.equal(calls.length,0);
    }
    assert.deepEqual(reference.stops,jsStops);
    assert.deepEqual(reference.restoredStops,jsRestoredStops);
    const outputDir=join(root,'pause');
    const first=await fakeRun(root,{outputDir,attemptLimit:1});
    assert.equal(reference.pause,first.result.series[0].status==='continue');
    const resumed=await fakeRun(root,{outputDir,attemptLimit:1});
    assert.equal(reference.resume,resumed.result.series[0].status==='complete');
    for (const samples of [false,true]) {
      const outputDir=join(root,`crash-${samples}`);
      await fakeRun(root,{outputDir,attemptLimit:1});
      await writeFile(join(outputDir,'cold-1.started.json'),'{}\n');
      if(samples) await writeFile(join(outputDir,'cold-1.jsonl'),'partial\n');
      const resumed=await fakeRun(root,{outputDir});
      assert.equal(resumed.result.series[0].status,'complete');
      const evidence=JSON.parse(await readFile(join(outputDir,'cold-1.jsonl.processes.json'),'utf8'));
      assert.equal(evidence.interrupted,true);
      assert.equal(reference.interrupted[Number(samples)],true);
      // The approved F# contract rejects this automatic repair; the pure regression covers both shapes.
    }
    const plan=formalPlan(join(root,'unused.mjs'), {runs:{count:2,minIntervalMinutes:15,ids:['formal-1','formal-2']}});
    const {bytes,planId}=registration(plan);
    const stamp = seconds => new Date(Date.parse('2026-01-01T00:00:00Z') + seconds*1000).toISOString();
    const jsInterval=(end,now) => {
      const summaries=[{planId,runId:'formal-1',start:{timestamp:stamp(0)},end:end===null?null:stamp(end),usable:false,problems:['excluded']},
        {planId,runId:'formal-2',start:{timestamp:stamp(now)},end:stamp(now+1),usable:true}];
      try { decideGh51FormalCandidates({planBytes:bytes,summaries}); return false; }
      catch(error) { assert.match(error.message,/has no summary/); return true; }
    };
    assert.deepEqual(reference.interval, [jsInterval(3000,3900),jsInterval(3000,3899),jsInterval(null,3900)]);
  } finally { await rm(root,{recursive:true,force:true}); }
});

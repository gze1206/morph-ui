import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync,mkdtempSync,mkdirSync,writeFileSync,rmSync} from 'node:fs';
import {execFileSync,spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {tmpdir} from 'node:os';
import {dirname,join,resolve} from 'node:path';
const paths=['tools/gh51-warm-pilot.mjs','tools/summarize-gh51-warm-pilot.mjs','tools/gh51-summary.mjs','tools/phase2-benchmark.mjs','tools/gh51-public.mjs'];
const run=(value,root=process.cwd())=>spawnSync('dotnet',[resolve('tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll'),'historical-source',root],{input:JSON.stringify(value),encoding:'utf8',timeout:30000});
const sha=b=>createHash('sha256').update(b).digest('hex');
for(const name of ['pilot-2026-12-12-warm.json','pilot-2026-12-12-warm60.json']) test(`GH-164 AC-6 historical source bytes and approval link ${name}`,t=>{
 const plan=readFileSync(`docs/benchmarks/gh-51/${name}`), commit=JSON.parse(plan).fixed.source.commit;
 if(spawnSync('git',['cat-file','-e',`${commit}^{commit}`]).status!==0){t.skip('Historical Git objects unavailable in shallow checkout');return;}
 const archived=Object.fromEntries(paths.map(p=>[p,execFileSync('git',['show',`${commit}:${p}`]).toString('base64')]));
 const input={planBase64:plan.toString('base64'),archived};
 const ok=run(input);assert.equal(ok.status,0,ok.stderr);const output=JSON.parse(ok.stdout);assert.equal(output.planId,sha(plan));assert.equal(output.sourceCommit,commit);
 for(const path of paths)assert.equal(output.files[path],sha(Buffer.from(archived[path],'base64')));
 const changed=structuredClone(input);changed.archived[paths[0]]=Buffer.from('changed').toString('base64');
 const bad=run(changed);assert.equal(bad.status,1);assert.equal(bad.stdout,'');
 const missing=structuredClone(input);delete missing.archived[paths[0]];assert.equal(run(missing).status,1);
 const altered=structuredClone(input);const edited=JSON.parse(plan);edited.fixed.source.commit='0'.repeat(40);altered.planBase64=Buffer.from(JSON.stringify(edited)).toString('base64');assert.equal(run(altered).status,1);
 const snapshot='ec20b5d7cb738023378ae888cb223276e56ba537';
 if(spawnSync('git',['cat-file','-e',`${snapshot}^{commit}`]).status===0){
  const other=Object.fromEntries(paths.map(p=>[p,execFileSync('git',['show',`${snapshot}:${p}`]).toString('base64')]));
  const mismatch=run({...input,archived:other});assert.equal(mismatch.status,1);assert.equal(mismatch.stdout,'');
 }
});

test('GH-164 AC-6 offline source validation rejects altered mapping and archive in a fresh repository',()=>{
 const root=mkdtempSync(join(tmpdir(),'gh164-history-'));
 const git=(...args)=>execFileSync('git',['-c','user.name=fixture','-c','user.email=fixture@example.invalid','-c','core.autocrlf=false',...args],{cwd:root,encoding:'utf8'}).trim();
 try {
  git('init','-q');for(const path of paths){mkdirSync(dirname(join(root,path)),{recursive:true});writeFileSync(join(root,path),`source ${path}\n`);}
  git('add','.');git('commit','-qm','source');const commit=git('rev-parse','HEAD');
  const plan=Buffer.from(JSON.stringify({fixed:{source:{commit}}})),planId=sha(plan);
  const archived=Object.fromEntries(paths.map(path=>[path,readFileSync(join(root,path)).toString('base64')]));
  const input={planBase64:plan.toString('base64'),archived};
  const mapping=join(root,'tools/measurement-host-approvals.json');
  const setEntries=entries=>{writeFileSync(mapping,JSON.stringify({version:1,entries}));git('add',mapping);git('commit','-qm','mapping');};
  const entry={planId,jsCommit:commit,fsharp:{}};
  setEntries([entry]);const ok=run(input,root);assert.equal(ok.status,0,ok.stderr);assert.equal(JSON.parse(ok.stdout).planId,planId);
  const originalBlob=git('rev-parse',`${commit}:${paths[0]}`),replacement=join(root,'.git','replacement');
  writeFileSync(replacement,'replacement');const replacementBlob=git('hash-object','-w',replacement);
  git('replace',originalBlob,replacementBlob);
  const replaced=run(input,root);assert.equal(replaced.status,0,replaced.stderr);
  git('replace','-d',originalBlob);
  for(const invalid of [[],[entry,entry],[{...entry,jsCommit:'0'.repeat(40)}]]){
   setEntries(invalid);const result=run(input,root);assert.equal(result.status,1);assert.equal(result.stdout,'');
  }
  for(const text of [JSON.stringify({version:2,entries:[entry]}),`{"version":2,"version":1,"entries":[${JSON.stringify(entry)}]}`]){
   writeFileSync(mapping,text);git('add',mapping);git('commit','-qm','invalid mapping');
   const result=run(input,root);assert.equal(result.status,1);assert.equal(result.stdout,'');
  }
  setEntries([entry]);
  for(const altered of [
   {...input,archived:{...archived,[paths[0]]:Buffer.from('modified').toString('base64')}},
   {...input,archived:{...archived,extra:''}},
   {...input,archived:{...archived,[paths[0]]:'%%%'}},
   {...input,planBase64:Buffer.from('changed').toString('base64')}
  ]){const result=run(altered,root);assert.equal(result.status,1);assert.equal(result.stdout,'');}
 } finally {rmSync(root,{recursive:true,force:true});}
});

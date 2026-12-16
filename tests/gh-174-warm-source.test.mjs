import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtempSync, mkdirSync, writeFileSync, rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {spawnSync, execFileSync} from 'node:child_process';
import {verifyGh51WarmPilotSummarizer, gh51WarmPilotSummarizerFiles} from '../tools/gh51-warm-pilot.mjs';

test('GH-174 warm source verifies real Git history and worktree against JS', () => {
  const root = mkdtempSync(join(tmpdir(), 'gh174-source-'));
  const git = (...args) => execFileSync('git', ['-c','user.name=test','-c','user.email=test@example.invalid',...args], {cwd:root,encoding:'utf8'}).trim();
  const compare = (commit, label) => {
    let expected, failed = false;
    try { expected = verifyGh51WarmPilotSummarizer(root, commit); } catch { failed = true; }
    const host = spawnSync('dotnet', ['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll', 'warm-source', root], {input:JSON.stringify({planCommit:commit}),encoding:'utf8',timeout:10000});
    if (failed) { assert.equal(host.status,1,label); assert.equal(host.stderr.trim(),'invalid-input',label); }
    else { assert.equal(host.status,0,`${label}: ${host.stderr}`); assert.equal(host.stdout,JSON.stringify(expected)+'\n',label); }
  };
  try {
    git('init','-q'); mkdirSync(join(root,'tools'));
    for (const file of gh51WarmPilotSummarizerFiles) writeFileSync(join(root,file),file+'\n');
    writeFileSync(join(root,'README.md'),'a\n'); git('add','-A'); git('commit','-qm','source');
    const commit=git('rev-parse','HEAD'); compare(commit,'clean');
    for (const invalid of [null, false, 3, {}, [], '', 'A'.repeat(40), 'f'.repeat(40)]) compare(invalid,`commit ${JSON.stringify(invalid)}`);
    writeFileSync(join(root,'README.md'),'b\n'); compare(commit,'dirty tracked'); git('commit','-qam','plan'); compare(commit,'later unrelated commit');
    writeFileSync(join(root,'new.txt'),'untracked'); compare(commit,'untracked'); rmSync(join(root,'new.txt'));
    git('update-index','--assume-unchanged','README.md'); compare(commit,'assume unchanged'); git('update-index','--no-assume-unchanged','README.md');
    git('update-index','--skip-worktree','README.md'); compare(commit,'skip worktree'); git('update-index','--no-skip-worktree','README.md');
    writeFileSync(join(root,'tools/gh51-warm-pilot.mjs'),'changed\n'); compare(commit,'dirty code'); git('commit','-qam','changed code'); compare(commit,'changed code committed');
  } finally { rmSync(root,{recursive:true,force:true}); }
});

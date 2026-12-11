import test from 'node:test';
import assert from 'node:assert/strict';
import {execFileSync} from 'node:child_process';
import {mkdtempSync, rmSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import * as benchmark from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-12: baseline source is the clean fixed commit', () => {
  const dir = mkdtempSync(join(tmpdir(), 'gh51-source-'));
  const git = (...args) => execFileSync('git', ['-c', 'commit.gpgsign=false', '-c', 'core.hooksPath=', ...args], {cwd: dir, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], timeout: 30000}).trim();
  try {
    git('init'); git('config', 'user.name', 'Test'); git('config', 'user.email', 'test@example.invalid');
    writeFileSync(join(dir, 'input.txt'), 'original');
    git('add', '.'); git('commit', '-m', 'base');
    const commit = git('rev-parse', 'HEAD');
    assert.doesNotThrow(() => benchmark.verifyGh51CleanSource(dir, commit));
    assert.throws(() => benchmark.verifyGh51CleanSource(dir, 'main'), /commit/i);
    assert.throws(() => benchmark.verifyGh51CleanSource(dir, 'f'.repeat(40)), /commit/i);
    writeFileSync(join(dir, 'input.txt'), 'changed');
    assert.throws(() => benchmark.verifyGh51CleanSource(dir, commit), /clean/i);
    git('add', 'input.txt');
    assert.throws(() => benchmark.verifyGh51CleanSource(dir, commit), /clean/i);
    git('reset', '--hard', commit);
    writeFileSync(join(dir, 'untracked.txt'), 'extra');
    assert.throws(() => benchmark.verifyGh51CleanSource(dir, commit), /clean/i);
    git('add', 'untracked.txt'); git('commit', '-m', 'next');
    assert.throws(() => benchmark.verifyGh51CleanSource(dir, commit), /commit/i);
  } finally { rmSync(dir, {recursive: true, force: true}); }
});

test('GH-51 AC-12: hidden index flags cannot conceal modified input', () => {
  const dir = mkdtempSync(join(tmpdir(), 'gh51-flags-'));
  const git = (...args) => execFileSync('git', ['-c', 'commit.gpgsign=false', '-c', 'core.hooksPath=', ...args], {cwd: dir, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], timeout: 30000}).trim();
  try {
    git('init'); git('config', 'user.name', 'Test'); git('config', 'user.email', 'test@example.invalid');
    writeFileSync(join(dir, 'input.txt'), 'original');
    git('add', '.'); git('commit', '-m', 'base');
    const commit = git('rev-parse', 'HEAD');
    for (const [set, clear] of [['--skip-worktree', '--no-skip-worktree'], ['--assume-unchanged', '--no-assume-unchanged']]) {
      git('update-index', set, 'input.txt');
      writeFileSync(join(dir, 'input.txt'), 'modified');
      assert.throws(() => benchmark.verifyGh51CleanSource(dir, commit), /index flags/i);
      writeFileSync(join(dir, 'input.txt'), 'original');
      git('update-index', clear, 'input.txt');
    }
    assert.doesNotThrow(() => benchmark.verifyGh51CleanSource(dir, commit));
    const previous = process.env.GIT_DIR;
    try {
      process.env.GIT_DIR = join(dir, 'not-a-repository');
      assert.doesNotThrow(() => benchmark.verifyGh51CleanSource(dir, commit));
    } finally {
      if (previous === undefined) delete process.env.GIT_DIR;
      else process.env.GIT_DIR = previous;
    }
  } finally { rmSync(dir, {recursive: true, force: true}); }
});

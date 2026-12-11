import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {readFileSync} from 'node:fs';
import {mkdtempSync, mkdirSync, writeFileSync, rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {execFileSync} from 'node:child_process';
import test from 'node:test';

const replay = JSON.parse(readFileSync(new URL('./fixtures/phase2/replay.json', import.meta.url)));

test('GH-27 AC-2: measured source must match the frozen commit', async () => {
  const {verifySource} = await import('../tools/phase2-benchmark.mjs');
  const dir = mkdtempSync(join(tmpdir(), 'gh27-source-'));
  const git = (...args) => execFileSync('git', args, {cwd: dir, stdio: 'pipe', timeout: 30000}).toString().trim();
  try {
    git('init'); git('config', 'user.name', 'Test'); git('config', 'user.email', 'test@example.invalid');
    mkdirSync(join(dir, 'runtimes')); mkdirSync(join(dir, 'docs'));
    writeFileSync(join(dir, 'runtimes', 'bench.js'), 'original');
    git('add', '.'); git('commit', '-m', 'base');
    const commit = git('rev-parse', 'HEAD');
    assert.doesNotThrow(() => verifySource(dir, commit));
    writeFileSync(join(dir, 'docs', 'results.md'), 'report');
    assert.doesNotThrow(() => verifySource(dir, commit));
    writeFileSync(join(dir, 'runtimes', 'bench.js'), 'changed');
    assert.throws(() => verifySource(dir, commit), /source/i);
    git('add', '.'); git('commit', '-m', 'changed');
    assert.throws(() => verifySource(dir, commit), /source/i);
    writeFileSync(join(dir, 'runtimes', 'extra.js'), 'new');
    assert.throws(() => verifySource(dir, git('rev-parse', 'HEAD')), /source/i);
  } finally { rmSync(dir, {recursive: true, force: true}); }
});

test('GH-27 AC-1: manual wrappers implement the common clipped click and visibility replay', async () => {
  const {buildManualWrappers} = await import('../runtimes/threejs/benchmark-manual.js');
  const ui = buildManualWrappers();
  assert.equal(ui.root.children.length, 2);
  try {
    for (const step of replay.sequences.find(sequence => sequence.id === 'nested-wrappers').steps) {
      if (step.action === 'click') {
        const event = ui.pickAt(...step.point);
        assert.deepEqual(event ? [event] : [], step.expect.events);
      }
      if (step.action === 'state') ui.updateState(step.patch);
    }
  } finally {
    ui.dispose();
  }
});

test('GH-27 AC-2: verifies the frozen plan and only compares complete, equivalent blocks', async () => {
  const {summarize} = await import('../tools/phase2-benchmark.mjs');
  const plan = JSON.stringify({groups: ['pass-off', 'pass-on'], metric: 'prepare-ms',
    minBlocks: 2, noise: 0.5, minGain: 1});
  const planId = createHash('sha256').update(plan).digest('hex');
  const freeze = {planId, timestamp: '2026-12-06T00:00:00Z'};
  const run = {planId, timestamp: '2026-12-06T00:01:00Z', conformant: true, blocks: [
    {order: ['pass-off', 'pass-on'], samples: [{metrics: {'prepare-ms': 9}}, {metrics: {'prepare-ms': 6}}]},
    {order: ['pass-on', 'pass-off'], samples: [{metrics: {'prepare-ms': 5}}, {metrics: {'prepare-ms': 7}}]},
    {order: ['pass-off', 'pass-on'], samples: [{metrics: {'prepare-ms': 100}}, {status: 'failed'}]},
  ]};
  const result = summarize(plan, freeze, run);
  assert.deepEqual(result.groups['pass-off'], {n: 2, p50: 7, p95: 9});
  assert.deepEqual(result.gain, {n: 2, p50: 2, p95: 3});
  assert.equal(result.decision, 'defer'); // Manual baseline absent.
  assert.throws(() => summarize(plan + ' ', freeze, run), /plan ID/);
  assert.throws(() => summarize(plan, {...freeze, timestamp: run.timestamp}, run), /before/);
});

test('GH-27 AC-3: editor samples require paired import/clone data and common declarations', async () => {
  const {summarizeEditor} = await import('../tools/phase2-benchmark.mjs');
  const expected = JSON.parse(JSON.stringify(replay.targets.unity));
  const editor = {
    declarations: expected.declarations,
    diagnostics: expected.diagnostics.map(({case: workload, id, field}) => ({case: workload, id, field})),
    samples: [{case: 'wrappers', importMs: 12, cloneMs: 2, nodes: 5},
      {case: 'wrappers', importMs: 10, cloneMs: 1, nodes: 5}],
  };
  assert.deepEqual(summarizeEditor(editor, expected).wrappers.cloneMs, {n: 2, p50: 1, p95: 2});
  assert.throws(() => summarizeEditor({...editor, diagnostics: []}, expected), /Missing Unity observation/);
  assert.throws(() => summarizeEditor({...editor, samples: [{case: 'wrappers', importMs: 12}]}, expected), /incomplete/);
});

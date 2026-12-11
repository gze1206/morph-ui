import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {mkdtemp, readFile, rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {gh51BlockOrder, writeGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {summarizeGh51Run} from '../tools/gh51-summary.mjs';

const groups = ['pass-off', 'pass-on', 'manual-optimized'];
const target = {engine: 'threejs', workload: 'wrappers', stage: 'display'};
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');

function plan(kind, extra = {}) {
  return Buffer.from(JSON.stringify({kind, target, groups, cache: 'cold', metrics: [{name: 'frame-ms', unit: 'ms'}],
    summary: {attempts: 2, comparisons: [{baseline: 'pass-off', candidate: 'pass-on', direction: 'lower-is-better'}]}, ...extra}));
}

// One block's raw file as the pilot connector writes it: excluded pilot samples keep their values.
async function block(root, planId, runId, index, values, status = 'excluded') {
  const order = gh51BlockOrder(groups, index);
  const samples = order.map((group, position) => ({...target, group, block: index, position, order, cache: 'cold', metric: 'frame-ms', unit: 'ms',
    status, value: values[group], ...(status === 'ok' ? {} : {reason: 'pilot sample; not a registered formal measurement'})}));
  const path = join(root, `block-${index}-${status}.jsonl`);
  await writeGh51RawSamples(path, {planId, runId}, samples);
  return {path, sha256: sha256(await readFile(path))};
}

// GH-51 AC-17: the run summary reads every block file by hash and reports p50 and p95 with ceil(p x n) and paired differences.
test('GH-51 AC-17: a pilot run is summarized from its block files without counting toward judgment', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-summary-'));
  try {
    const bytes = plan('pilot');
    const planId = sha256(bytes);
    const files = [await block(root, planId, 'pilot-1', 0, {'pass-off': 10, 'pass-on': 8, 'manual-optimized': 5}),
      await block(root, planId, 'pilot-1', 1, {'pass-off': 12, 'pass-on': 11, 'manual-optimized': 6})];
    const result = await summarizeGh51Run({planBytes: bytes, runId: 'pilot-1', files});
    assert.equal(result.planId, planId);
    assert.deepEqual(result.files, files);
    assert.equal(result.summaries.length, 1);
    const [summary] = result.summaries;
    assert.equal(summary.metric, 'frame-ms');
    // Pilot samples are excluded, so the formal summary has no accepted block.
    assert.equal(summary.formal.excludedCount, 2);
    assert.deepEqual(summary.formal.difference, {n: 0, p50: null, p95: null});
    // The descriptive pilot view uses the excluded values, for noise and warm-up planning only.
    assert.equal(summary.pilotDescriptive.forJudgment, false);
    assert.deepEqual(summary.pilotDescriptive.groups['pass-off'], {n: 2, p50: 10, p95: 12});
    assert.deepEqual(summary.pilotDescriptive.difference, {n: 2, p50: 1, p95: 2});
  } finally { await rm(root, {recursive: true, force: true}); }
});

test('GH-51 AC-17: a formal run is summarized and has no pilot view', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-summary-'));
  try {
    const bytes = plan('formal');
    const planId = sha256(bytes);
    const files = [await block(root, planId, 'run-1', 0, {'pass-off': 10, 'pass-on': 8, 'manual-optimized': 5}, 'ok'),
      await block(root, planId, 'run-1', 1, {'pass-off': 12, 'pass-on': 11, 'manual-optimized': 6}, 'ok')];
    const [summary] = (await summarizeGh51Run({planBytes: bytes, runId: 'run-1', files})).summaries;
    assert.deepEqual(summary.formal.difference, {n: 2, p50: 1, p95: 2});
    assert.equal(summary.pilotDescriptive, null);
  } finally { await rm(root, {recursive: true, force: true}); }
});

test('GH-51 AC-17: the run summary refuses files that do not belong to the plan and run', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-summary-'));
  try {
    const bytes = plan('pilot');
    const planId = sha256(bytes);
    const values = {'pass-off': 10, 'pass-on': 8, 'manual-optimized': 5};
    const first = await block(root, planId, 'pilot-1', 0, values);
    await assert.rejects(summarizeGh51Run({planBytes: bytes, runId: 'pilot-1', files: [{...first, sha256: '0'.repeat(64)}]}), /hash/i);
    await assert.rejects(summarizeGh51Run({planBytes: bytes, runId: 'pilot-2', files: [first]}), /header/i);
    await assert.rejects(summarizeGh51Run({planBytes: bytes, runId: 'pilot-1', files: [first, first]}), /duplicate/i);
    await assert.rejects(summarizeGh51Run({planBytes: bytes, runId: 'pilot-1', files: []}), /files/i);
    await assert.rejects(summarizeGh51Run({planBytes: plan('pilot', {summary: undefined}), runId: 'pilot-1', files: [first]}), /summary/i);
    const other = plan('pilot', {cache: 'warm'});
    await assert.rejects(summarizeGh51Run({planBytes: other, runId: 'pilot-1', files: [first]}), /header/i);
  } finally { await rm(root, {recursive: true, force: true}); }
});

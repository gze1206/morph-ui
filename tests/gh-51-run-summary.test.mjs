import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {mkdtemp, readFile, rm, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {gh51BlockOrder, writeGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {summarizeGh51Run} from '../tools/gh51-summary.mjs';

const groups = ['pass-off', 'pass-on', 'manual-optimized'];
const target = {engine: 'threejs', workload: 'wrappers', stage: 'display'};
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
const pilotReason = 'pilot sample; not a registered formal measurement';

// Review round 1: the direction belongs to the metric, so a comparison cannot flip the sign of an opposite-direction metric.
function plan(kind, extra = {}) {
  return Buffer.from(JSON.stringify({kind, target, groups, cache: 'cold',
    metrics: [{name: 'frame-ms', unit: 'ms', direction: 'lower-is-better'}, {name: 'fps', unit: 'fps', direction: 'higher-is-better'}],
    summary: {attempts: 2, comparisons: [{baseline: 'pass-off', candidate: 'pass-on'}]}, ...extra}));
}

// One block's raw file and process evidence as the pilot connector writes them: excluded pilot samples keep their values.
async function block(root, planId, runId, index, values, {status = 'excluded', reason = pilotReason, evidence = {}} = {}) {
  const order = gh51BlockOrder(groups, index);
  const samples = order.flatMap((group, position) => [['frame-ms', 'ms', values[group]], ['fps', 'fps', 1000 / values[group]]].map(([metric, unit, value]) =>
    ({...target, group, block: index, position, order, cache: 'cold', metric, unit, status, value, ...(status === 'ok' ? {} : {reason})})));
  const path = join(root, `block-${index}-${status}-${Math.random().toString(16).slice(2)}.jsonl`);
  await writeGh51RawSamples(path, {planId, runId}, samples);
  const processes = path + '.processes.json';
  await writeFile(processes, JSON.stringify({pilot: true, freeze: {planId}, start: {planId}, registration: {authenticated: true}, runId, blockIndex: index,
    processesComplete: true, isolationAfter: 'unchanged', fixed: {applied: true, after: {source: 'clean', inputs: 'unchanged', external: 'unchanged'}}, ...evidence}) + '\n');
  return {path, sha256: sha256(await readFile(path)), processes: {path: processes, sha256: sha256(await readFile(processes))}};
}

// GH-51 AC-17 (part: sample counts, ceil(p x n) percentiles and paired differences): the run summary reads every block file by hash.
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
    assert.deepEqual(result.blocks.map(x => [x.block, x.usable]), [[0, true], [1, true]]);
    const [frame, fps] = result.summaries;
    assert.deepEqual([frame.metric, frame.direction, fps.metric, fps.direction], ['frame-ms', 'lower-is-better', 'fps', 'higher-is-better']);
    assert.equal(frame.formal.excludedCount, 2);
    assert.deepEqual(frame.formal.difference, {n: 0, p50: null, p95: null});
    assert.equal(frame.pilotDescriptive.forJudgment, false);
    assert.deepEqual(frame.pilotDescriptive.groups['pass-off'], {n: 2, p50: 10, p95: 12});
    assert.deepEqual(frame.pilotDescriptive.difference, {n: 2, p50: 1, p95: 2});
    // A higher-is-better metric keeps improvements positive too: pass-on has more frames per second.
    assert.ok(fps.pilotDescriptive.difference.p50 > 0);
  } finally { await rm(root, {recursive: true, force: true}); }
});

test('GH-51 AC-17: a formal run is summarized and has no pilot view', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-summary-'));
  try {
    const bytes = plan('formal');
    const planId = sha256(bytes);
    const files = [await block(root, planId, 'run-1', 0, {'pass-off': 10, 'pass-on': 8, 'manual-optimized': 5}, {status: 'ok'}),
      await block(root, planId, 'run-1', 1, {'pass-off': 12, 'pass-on': 11, 'manual-optimized': 6}, {status: 'ok'})];
    const [frame] = (await summarizeGh51Run({planBytes: bytes, runId: 'run-1', files})).summaries;
    assert.deepEqual(frame.formal.difference, {n: 2, p50: 1, p95: 2});
    assert.equal(frame.pilotDescriptive, null);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// Review round 1: a block whose own evidence says it changed, failed or was not authenticated stays out of the pilot view.
test('GH-51 AC-17: blocks with incomplete evidence and other exclusions stay out of the pilot view', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-summary-'));
  try {
    const bytes = plan('pilot', {summary: {attempts: 6, comparisons: [{baseline: 'pass-off', candidate: 'pass-on'}]}});
    const planId = sha256(bytes);
    const values = {'pass-off': 10, 'pass-on': 8, 'manual-optimized': 5};
    const files = [
      await block(root, planId, 'pilot-1', 0, values),
      await block(root, planId, 'pilot-1', 1, values, {evidence: {processesComplete: false}}),
      await block(root, planId, 'pilot-1', 2, values, {evidence: {isolationAfter: 'changed'}}),
      await block(root, planId, 'pilot-1', 3, values, {evidence: {fixed: {applied: true, after: {source: 'dirty', inputs: 'unchanged', external: 'unchanged'}}}}),
      await block(root, planId, 'pilot-1', 4, values, {evidence: {registration: {authenticated: false}}}),
      await block(root, planId, 'pilot-1', 5, values, {reason: 'warm-up run'}),
    ];
    const result = await summarizeGh51Run({planBytes: bytes, runId: 'pilot-1', files});
    assert.deepEqual(result.blocks.map(x => x.usable), [true, false, false, false, false, true]);
    assert.match(result.blocks[1].reasons.join(' '), /processesComplete/);
    assert.match(result.blocks[2].reasons.join(' '), /isolation/);
    assert.match(result.blocks[3].reasons.join(' '), /source/);
    assert.match(result.blocks[4].reasons.join(' '), /registration/);
    const [frame] = result.summaries;
    assert.equal(frame.pilotDescriptive.difference.n, 1);
    assert.deepEqual(frame.pilotDescriptive.excludedBlocks, [1, 2, 3, 4, 5]);
    assert.ok(frame.pilotDescriptive.exclusionReasons.some(x => x.block === 5 && x.reason === 'warm-up run'));
    assert.ok(frame.pilotDescriptive.exclusionReasons.some(x => x.block === 1 && /block evidence/.test(x.reason)));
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
    // Review round 1: process evidence is required, checked by hash and must name the same plan, run and block.
    const {processes, ...withoutProcesses} = first;
    await assert.rejects(summarizeGh51Run({planBytes: bytes, runId: 'pilot-1', files: [withoutProcesses]}), /process evidence/i);
    await assert.rejects(summarizeGh51Run({planBytes: bytes, runId: 'pilot-1', files: [{...first, processes: {...processes, sha256: '0'.repeat(64)}}]}), /process evidence/i);
    const wrongBlock = await block(root, planId, 'pilot-1', 1, values, {evidence: {blockIndex: 0}});
    await assert.rejects(summarizeGh51Run({planBytes: bytes, runId: 'pilot-1', files: [wrongBlock]}), /process evidence/i);
    const missingDirection = Buffer.from(JSON.stringify({...JSON.parse(bytes), metrics: [{name: 'frame-ms', unit: 'ms'}]}));
    await assert.rejects(summarizeGh51Run({planBytes: missingDirection, runId: 'pilot-1', files: [first]}), /direction/i);
  } finally { await rm(root, {recursive: true, force: true}); }
});

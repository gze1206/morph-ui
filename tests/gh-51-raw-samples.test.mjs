import test from 'node:test';
import assert from 'node:assert/strict';
import {existsSync, mkdtempSync, readFileSync, rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import * as benchmark from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-16: raw samples preserve failures and cannot overwrite prior records', async () => {
  const root = mkdtempSync(join(tmpdir(), 'gh51-raw-'));
  try {
    const output = join(root, 'samples.jsonl');
    const header = {planId: 'a'.repeat(64), runId: 'run-1'};
    const sample = {engine: 'example', workload: 'hud', stage: 'state-1', group: 'off', block: 0,
      position: 0, order: ['off', 'on'], cache: 'warm', metric: 'update-cpu-ms', unit: 'ms', status: 'ok', value: 1.5};
    const failed = {...sample, group: 'on', position: 1, status: 'failed', value: null, reason: 'process error'};
    await benchmark.writeGh51RawSamples(output, header, [sample, failed]);
    const lines = readFileSync(output, 'utf8').trimEnd().split('\n').map(JSON.parse);
    assert.deepEqual(lines, [{type: 'header', ...header}, {type: 'sample', ...sample}, {type: 'sample', ...failed}]);
    await assert.rejects(benchmark.writeGh51RawSamples(output, header, [sample]), /EEXIST/);
    assert.equal(readFileSync(output, 'utf8').trimEnd().split('\n').length, 3);
    const invalid = join(root, 'invalid.jsonl');
    await assert.rejects(benchmark.writeGh51RawSamples(invalid, header, [{...sample, value: NaN}]), /value/i);
    assert.equal(existsSync(invalid), false);
    await assert.rejects(benchmark.writeGh51RawSamples(invalid, header, [{...failed, reason: ''}]), /reason/i);
    await assert.rejects(benchmark.writeGh51RawSamples(invalid, header, [{...sample, position: 1}]), /order/i);
    await assert.rejects(benchmark.writeGh51RawSamples(invalid, header, [{...sample, status: 'ok', reason: 'unexpected'}]), /reason/i);
    await assert.rejects(benchmark.writeGh51RawSamples(invalid, {...header, planId: 'invalid'}, [sample]), /header/i);
    const excluded = {...sample, status: 'excluded', reason: 'predeclared condition'};
    const rejectedFrame = {...failed, metric: 'frame-ms', status: 'not-applicable', reason: 'rejected replacement'};
    const missing = {...failed, status: 'missing', cache: 'cold', reason: 'missing\nprocess output'};
    await benchmark.writeGh51RawSamples(invalid, header, [excluded, rejectedFrame, missing]);
    const preserved = readFileSync(invalid, 'utf8').trimEnd().split('\n').map(JSON.parse);
    assert.deepEqual(preserved.slice(1), [{type: 'sample', ...excluded}, {type: 'sample', ...rejectedFrame}, {type: 'sample', ...missing}]);
  } finally { rmSync(root, {recursive: true, force: true}); }
});

test('GH-51 AC-16: metrics unavailable by design retain not-applicable status', async () => {
  const root = mkdtempSync(join(tmpdir(), 'gh51-na-'));
  try {
    const output = join(root, 'samples.jsonl');
    const header = {planId: 'a'.repeat(64), runId: 'run-2'};
    const sample = {engine: 'memory', workload: 'frame', stage: 'static', group: 'off', block: 0,
      position: 0, order: ['off', 'on'], cache: 'cold', metric: 'draw-calls', unit: 'count',
      status: 'not-applicable', value: null, reason: 'in-memory backend has no GPU draw'};
    await benchmark.writeGh51RawSamples(output, header, [sample]);
    assert.deepEqual(JSON.parse(readFileSync(output, 'utf8').trimEnd().split('\n')[1]), {type: 'sample', ...sample});
  } finally { rmSync(root, {recursive: true, force: true}); }
});

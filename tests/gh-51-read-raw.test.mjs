import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {mkdtempSync, readFileSync, rmSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import * as benchmark from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-16 AC-17: read one hash-bound raw file and reject mismatched evidence', async () => {
  const root = mkdtempSync(join(tmpdir(), 'gh51-read-'));
  try {
    const path = join(root, 'raw.jsonl');
    const header = {planId: 'a'.repeat(64), runId: 'run-1'};
    const sample = {engine: 'test', workload: 'hud', stage: 'state', group: 'off', block: 0,
      position: 0, order: ['off', 'on'], cache: 'warm', metric: 'update-cpu-ms', unit: 'ms', status: 'ok', value: 1};
    await benchmark.writeGh51RawSamples(path, header, [sample]);
    const bytes = readFileSync(path);
    const sha256 = createHash('sha256').update(bytes).digest('hex');
    assert.deepEqual(await benchmark.readGh51RawSamples(path, {...header, sha256}), {header, samples: [sample]});
    await assert.rejects(benchmark.readGh51RawSamples(path, {...header, sha256: '0'.repeat(64)}), /hash/i);
    await assert.rejects(benchmark.readGh51RawSamples(path, {...header, sha256, runId: 'other'}), /header/i);
    const invalid = Buffer.from('{"type":"header"}\nnot-json\n');
    writeFileSync(join(root, 'invalid.jsonl'), invalid);
    await assert.rejects(benchmark.readGh51RawSamples(join(root, 'invalid.jsonl'), {...header, sha256: createHash('sha256').update(invalid).digest('hex')}), /json/i);
  } finally { rmSync(root, {recursive: true, force: true}); }
});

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
    const candidate = {...sample, group: 'on', position: 1, value: 0.5};
    await benchmark.writeGh51RawSamples(path, header, [sample, candidate]);
    const bytes = readFileSync(path);
    const sha256 = createHash('sha256').update(bytes).digest('hex');
    const loaded = await benchmark.readGh51RawSamples(path, {...header, sha256});
    assert.deepEqual(loaded, {header, samples: [sample, candidate]});
    const config = {groups: ['off', 'on'], baseline: 'off', candidate: 'on', direction: 'lower-is-better', attempts: 1,
      scope: {engine: 'test', workload: 'hud', stage: 'state', cache: 'warm', metric: 'update-cpu-ms', unit: 'ms'}};
    assert.deepEqual(benchmark.gh51PairedSummary(loaded.header, config, loaded.samples).difference, {n: 1, p50: 0.5, p95: 0.5});
    await assert.rejects(benchmark.readGh51RawSamples(path, {...header, sha256: '0'.repeat(64)}), /hash/i);
    await assert.rejects(benchmark.readGh51RawSamples(path, {...header, sha256, runId: 'other'}), /header/i);
    const invalid = Buffer.from('{"type":"header"}\nnot-json\n');
    writeFileSync(join(root, 'invalid.jsonl'), invalid);
    await assert.rejects(benchmark.readGh51RawSamples(join(root, 'invalid.jsonl'), {...header, sha256: createHash('sha256').update(invalid).digest('hex')}), /json/i);
    const noNewline = bytes.subarray(0, -1);
    writeFileSync(join(root, 'incomplete.jsonl'), noNewline);
    await assert.rejects(benchmark.readGh51RawSamples(join(root, 'incomplete.jsonl'), {...header, sha256: createHash('sha256').update(noNewline).digest('hex')}), /json/i);
    for (const [name, data] of [
      ['duplicate', Buffer.from(bytes.toString('utf8').replace('"value":1', '"value":99,"value":1'))],
      ['crlf', Buffer.from(bytes.toString('utf8').replaceAll('\n', '\r\n'))],
      ['bom', Buffer.concat([Buffer.from([0xef, 0xbb, 0xbf]), bytes])],
    ]) {
      const changed = join(root, name + '.jsonl');
      writeFileSync(changed, data);
      await assert.rejects(benchmark.readGh51RawSamples(changed, {...header, sha256: createHash('sha256').update(data).digest('hex')}), /canonical/i);
    }
    await assert.rejects(benchmark.readGh51RawSamples(path, {...header, planId: 'b'.repeat(64), sha256}), /header/i);
  } finally { rmSync(root, {recursive: true, force: true}); }
});

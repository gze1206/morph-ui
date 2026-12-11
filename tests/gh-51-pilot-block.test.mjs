import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {mkdtemp, readFile, rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {runGh51PilotBlock} from '../tools/gh51-pilot.mjs';

// GH-51 AC-14 AC-15 AC-16: registered metadata, process order and excluded pilot samples stay connected.
test('pilot block runs registered groups in attempt order and preserves failures', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-pilot-'));
  try {
    const groups = ['pass-off', 'pass-on', 'manual-optimized'];
    const commands = Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: ['-e',
      group === 'pass-on' ? 'process.exit(3)' : `process.stdout.write(JSON.stringify({group:${JSON.stringify(group)},measurementReady:false,metrics:{'frame-ms':2.5}}))`]}]));
    const bytes = Buffer.from(JSON.stringify({kind: 'pilot', groups, commands, cache: 'cold', metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 10000}));
    const planId = createHash('sha256').update(bytes).digest('hex');
    const commit = 'a'.repeat(40);
    const freeze = {planId, commit, planUrl: `https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/pilot.json`,
      recordUrl: 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456', timestamp: '2026-01-01T00:00:00Z'};
    const start = {planId, timestamp: '2026-01-01T00:00:01Z'};
    const output = join(root, 'samples.jsonl');
    const result = await runGh51PilotBlock({planBytes: bytes, freeze, start, runId: 'pilot-1', blockIndex: 1, cwd: root, output});
    assert.deepEqual(result.order, ['pass-off', 'manual-optimized', 'pass-on']);
    assert.deepEqual(result.samples.map(x => x.status), ['excluded', 'excluded', 'failed']);
    assert.deepEqual(result.samples.map(x => x.value), [2.5, 2.5, null]);
    assert.match(result.samples[0].reason, /pilot/i);
    const lines = (await readFile(output, 'utf8')).trimEnd().split('\n').map(JSON.parse);
    assert.equal(lines[0].runId, 'pilot-1');
    assert.deepEqual(lines.slice(1).map(x => x.group), result.order);
    const evidence = JSON.parse(await readFile(output + '.processes.json', 'utf8'));
    assert.equal(evidence.pilot, true);
    assert.deepEqual(evidence.processRecords.map(x => x.status), ['ok', 'ok', 'exit-failed']);
    assert.equal(evidence.processRecords[2].exitCode, 3);
    await assert.rejects(runGh51PilotBlock({planBytes: bytes, freeze, start, runId: 'pilot-1', blockIndex: 1, cwd: root, output}), /exist/i);
    await assert.rejects(runGh51PilotBlock({planBytes: bytes, freeze, start: {...start, timestamp: freeze.timestamp}, runId: 'pilot-2', blockIndex: 0, cwd: root, output: join(root, 'invalid.jsonl')}), /before/i);
    await assert.rejects(runGh51PilotBlock({planBytes: bytes, freeze, start, runId: 'formal-1', blockIndex: 0, cwd: root, output: join(root, 'formal.jsonl')}), /pilot plan/i);
    commands['pass-off'].args = ['-e', 'process.stdout.write("not-json")'];
    commands['manual-optimized'].args = ['-e', 'process.stdout.write(JSON.stringify({group:"manual-optimized",metrics:{}}))'];
    const changed = Buffer.from(JSON.stringify({kind: 'pilot', groups, commands, cache: 'cold', metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 10000}));
    const changedId = createHash('sha256').update(changed).digest('hex');
    const malformed = await runGh51PilotBlock({planBytes: changed, freeze: {...freeze, planId: changedId},
      start: {...start, planId: changedId}, runId: 'pilot-2', blockIndex: 0, cwd: root, output: join(root, 'malformed.jsonl')});
    assert.deepEqual(malformed.samples.map(x => x.status), ['failed', 'failed', 'missing']);
    assert.match(malformed.samples[0].reason, /invalid pilot collector output/i);
  } finally { await rm(root, {recursive: true, force: true}); }
});

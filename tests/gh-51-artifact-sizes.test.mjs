import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {mkdtempSync, rmSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import * as benchmark from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-1: artifact sizes count the same bytes whose hashes are checked', async () => {
  const root = mkdtempSync(join(tmpdir(), 'gh51-sizes-'));
  try {
    const stage = Buffer.from('한글\n');
    const bundle = Buffer.from([0, 1, 2, 255]);
    writeFileSync(join(root, 'stage.json'), stage);
    writeFileSync(join(root, 'bundle.bin'), bundle);
    const entry = (path, kind, bytes) => ({path, kind, sha256: createHash('sha256').update(bytes).digest('hex')});
    const manifest = [{...entry('stage.json', 'stage', stage), stage: 'serialize'}, entry('bundle.bin', 'bundle', bundle)];
    assert.deepEqual(await benchmark.gh51ArtifactSizes(root, manifest), [
      {...manifest[0], bytes: stage.length}, {...manifest[1], bytes: bundle.length},
    ]);
    await assert.rejects(benchmark.gh51ArtifactSizes(root, [{...manifest[0], kind: 'unknown'}]), /kind/i);
    await assert.rejects(benchmark.gh51ArtifactSizes(root, [{...manifest[0], stage: ''}]), /stage/i);
    await assert.rejects(benchmark.gh51ArtifactSizes(root, [{...manifest[1], stage: 'serialize'}]), /stage/i);
    writeFileSync(join(root, 'stage.json'), 'different');
    await assert.rejects(benchmark.gh51ArtifactSizes(root, manifest), /hash mismatch/i);
  } finally { rmSync(root, {recursive: true, force: true}); }
});

test('GH-51 AC-1: one file can have stage and bundle roles without duplicate roles', async () => {
  const root = mkdtempSync(join(tmpdir(), 'gh51-roles-'));
  try {
    const bytes = Buffer.alloc(0);
    writeFileSync(join(root, 'shared.bin'), bytes);
    const sha256 = createHash('sha256').update(bytes).digest('hex');
    const stage = {path: 'shared.bin', sha256, kind: 'stage', stage: 'serialize'};
    const bundle = {path: 'shared.bin', sha256, kind: 'bundle'};
    assert.deepEqual(await benchmark.gh51ArtifactSizes(root, [stage, bundle]), [
      {...stage, bytes: 0}, {...bundle, bytes: 0},
    ]);
    await assert.rejects(benchmark.gh51ArtifactSizes(root, [stage, {...stage, stage: 'layout'}]), /duplicate/i);
    await assert.rejects(benchmark.gh51ArtifactSizes(root, [stage, {...bundle, sha256: '0'.repeat(64)}]), /hash/i);
    await assert.rejects(benchmark.gh51ArtifactSizes(root, [{...stage, compressed: true}]), /field/i);
    await assert.rejects(benchmark.gh51ArtifactSizes(root, []), /manifest/i);
    await assert.rejects(benchmark.gh51ArtifactSizes(root, [{...stage, stage: '  '}]), /stage/i);
  } finally { rmSync(root, {recursive: true, force: true}); }
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {mkdtempSync, mkdirSync, rmSync, symlinkSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import * as benchmark from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-12: declared input and build file hashes must match bytes', async () => {
  const root = mkdtempSync(join(tmpdir(), 'gh51-files-'));
  try {
    mkdirSync(join(root, 'build'));
    writeFileSync(join(root, 'build', 'output.bin'), Buffer.from([0, 1, 2, 255]));
    const hash = createHash('sha256').update(Buffer.from([0, 1, 2, 255])).digest('hex');
    const manifest = [{path: 'build/output.bin', sha256: hash}];
    assert.deepEqual(await benchmark.verifyGh51FileHashes(root, manifest), manifest);
    await assert.rejects(benchmark.verifyGh51FileHashes(root, [{...manifest[0], sha256: '0'.repeat(64)}]), /hash/i);
    await assert.rejects(benchmark.verifyGh51FileHashes(root, [{...manifest[0], path: '../outside'}]), /path/i);
    await assert.rejects(benchmark.verifyGh51FileHashes(root, [{...manifest[0], path: 'build\\output.bin'}]), /path/i);
    await assert.rejects(benchmark.verifyGh51FileHashes(root, [{...manifest[0], sha256: 'bad'}]), /hash/i);
    await assert.rejects(benchmark.verifyGh51FileHashes(root, [{...manifest[0], path: 'build'}]), /not a regular file/i);
    await assert.rejects(benchmark.verifyGh51FileHashes(root, [{...manifest[0], path: 'missing.bin'}]), /ENOENT/i);
    for (const path of ['/absolute', 'build//output.bin', 'build/./output.bin', 'build/a:stream', 'build/\0bad']) {
      await assert.rejects(benchmark.verifyGh51FileHashes(root, [{...manifest[0], path}]), /path/i);
    }
    if (process.platform === 'win32') {
      await assert.rejects(benchmark.verifyGh51FileHashes(root, [manifest[0], {...manifest[0], path: 'BUILD/OUTPUT.BIN'}]), /duplicate/i);
    }
    await assert.rejects(benchmark.verifyGh51FileHashes(root, [manifest[0], manifest[0]]), /duplicate/i);
    await assert.rejects(benchmark.verifyGh51FileHashes(root, []), /manifest/i);
  } finally { rmSync(root, {recursive: true, force: true}); }
});

test('GH-51 AC-12: symbolic-link inputs are rejected', async t => {
  const root = mkdtempSync(join(tmpdir(), 'gh51-links-'));
  try {
    writeFileSync(join(root, 'real.txt'), 'value');
    try { symlinkSync(join(root, 'real.txt'), join(root, 'link.txt'), 'file'); }
    catch (error) {
      if (['EPERM', 'EACCES'].includes(error.code)) { t.skip('Symbolic link creation is unavailable'); return; }
      throw error;
    }
    const sha256 = createHash('sha256').update('value').digest('hex');
    await assert.rejects(benchmark.verifyGh51FileHashes(root, [{path: 'link.txt', sha256}]), /symbolic link/i);
  } finally { rmSync(root, {recursive: true, force: true}); }
});

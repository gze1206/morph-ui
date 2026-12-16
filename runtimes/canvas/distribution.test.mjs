import test from 'node:test';
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { createHash } from 'node:crypto';
import { pathToFileURL } from 'node:url';

test('GH-157 AC-2 distribution is a single importable ESM with a matching manifest', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'morph-canvas-'));
  try {
    execFileSync(process.execPath, ['tools/build-canvas.mjs', dir], { stdio: 'pipe' });
    const manifest = JSON.parse(await readFile(join(dir, 'manifest.json'), 'utf8'));
    assert.match(manifest.revision, /^[a-f0-9]{40}$/);
    const bytes = await readFile(join(dir, 'morph-canvas.mjs'));
    assert.equal(manifest.files['morph-canvas.mjs'], createHash('sha256').update(bytes).digest('hex'));
    const api = await import(pathToFileURL(join(dir, 'morph-canvas.mjs')));
    assert.equal(typeof api.createCanvasBackend, 'function');
    assert.equal(typeof api.createBrowserTextHost, 'function');
  } finally { await rm(dir, { recursive: true, force: true }); }
});

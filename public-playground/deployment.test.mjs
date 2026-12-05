import assert from 'node:assert/strict';
import { mkdir, mkdtemp, readdir, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';

import { buildPublicPlayground } from './build.mjs';
import { servePublicPlayground } from './serve.mjs';

test('GH-6 AC-2 serves only deployable files with the same policy as the host headers', async t => {
  const output = await mkdtemp(join(tmpdir(), 'morph-dist-'));
  const server = await servePublicPlayground(output);
  t.after(async () => {
    await server.close();
    await rm(output, { recursive: true, force: true });
  });
  await buildPublicPlayground(output);
  const home = await fetch(server.url);
  assert.equal(home.status, 200);
  assert.match(home.headers.get('content-security-policy') ?? '', /connect-src 'none'/);
  const hostHeaders = await readFile(join(output, '_headers'), 'utf8');
  assert.ok(hostHeaders.includes(home.headers.get('content-security-policy')));
  for (const path of ['public-playground/compile-worker.mjs', 'public-dsl/compiler.mjs']) {
    const response = await fetch(server.url + path);
    assert.equal(response.status, 200);
    assert.match(response.headers.get('content-type'), /javascript/);
    assert.equal(response.headers.get('content-security-policy'), home.headers.get('content-security-policy'));
  }
  for (const path of ['api/state', 'api/render', 'api/save', 'playground/server.js', 'demo/hud/Program.fs', '_headers']) {
    assert.equal((await fetch(server.url + path)).status, 404, path);
    assert.equal((await fetch(server.url + path, { method: 'POST', body: 'example' })).status, 404, path);
  }
  const files = await readdir(output, { recursive: true });
  assert.ok(!files.some(path => /(^|[\\/])(server\.(m?js)|node_modules|api|src)([\\/]|$)|\.fs(proj)?$/.test(path)));
});

test('GH-6 AC-2 detects unexpected files left in the build destination', async t => {
  const output = await mkdtemp(join(tmpdir(), 'morph-dist-'));
  t.after(() => rm(output, { recursive: true, force: true }));
  await mkdir(join(output, 'api'));
  await writeFile(join(output, 'api', 'compile.js'), 'unexpected fixture');
  await assert.rejects(buildPublicPlayground(output), /Unexpected output entry/);
  assert.equal(await readFile(join(output, 'api', 'compile.js'), 'utf8'), 'unexpected fixture');
});

import assert from 'node:assert/strict';
import { mkdir, mkdtemp, realpath, rm, symlink, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { realpathWithin } from './static-server.js';

test('keeps resolved static files within the public root', async t => {
  const sandbox = await mkdtemp(join(tmpdir(), 'morph-static-'));
  t.after(() => rm(sandbox, { recursive: true, force: true }));
  const root = await realpath(sandbox);
  const publicRoot = join(root, 'public');
  const inside = join(publicRoot, 'inside');
  const outside = join(root, 'public-sibling');
  await mkdir(inside, { recursive: true });
  await mkdir(outside);

  const file = 'marker.txt';
  await writeFile(join(inside, file), 'test fixture');
  await writeFile(join(outside, file), 'test fixture');

  const type = process.platform === 'win32' ? 'junction' : 'dir';
  const insideLink = join(publicRoot, 'inside-link');
  const outsideLink = join(publicRoot, 'outside-link');
  try {
    await symlink(inside, insideLink, type);
    await symlink(outside, outsideLink, type);
  } catch (error) {
    if (!['EACCES', 'EPERM', 'ENOSYS', 'ENOTSUP', 'EOPNOTSUPP'].includes(error.code)) throw error;
    t.skip(`Cannot create a directory ${type === 'junction' ? 'junction' : 'symlink'}: ${error.code}`);
    return;
  }

  assert.equal(await realpathWithin(publicRoot, join(insideLink, file)), join(inside, file));
  assert.equal(await realpathWithin(publicRoot, join(outsideLink, file)), null);
});

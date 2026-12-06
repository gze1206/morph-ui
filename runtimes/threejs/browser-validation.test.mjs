import {test} from 'node:test';
import assert from 'node:assert/strict';
import {mkdtemp, readFile, rm, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {spawnSync} from 'node:child_process';
import {fileURLToPath} from 'node:url';

// GH-31 AC-4: the common verification entry point includes the evidence regression.
test('common verification runs the evidence regression', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'gh31-verify-'));
  try {
    const hook = join(dir, 'hook.cjs');
    const sdk = JSON.parse(await readFile(new URL('../../global.json', import.meta.url), 'utf8')).sdk.version;
    await writeFile(hook, `const child = require('node:child_process');
      child.spawnSync = (command, args) => {
        console.log('VERIFY_ARGS ' + JSON.stringify(args));
        return {status: 0, stdout: ${JSON.stringify(sdk)}, stderr: ''};
      };
      require('node:module').syncBuiltinESMExports();`);
    const verify = fileURLToPath(new URL('../../tools/verify.mjs', import.meta.url));
    const result = spawnSync(process.execPath, ['--require', hook, verify, '--skip-godot'], {encoding: 'utf8', timeout: 15000});
    assert.equal(result.status, 0, result.stderr);
    const calls = result.stdout.split(/\r?\n/).filter(line => line.startsWith('VERIFY_ARGS '))
      .map(line => JSON.parse(line.slice('VERIFY_ARGS '.length)));
    assert.ok(calls.some(args => args.includes('--test') && args.includes('runtimes/threejs/browser-validation.test.mjs')),
      'common verification must execute the evidence regression');
  } finally { await rm(dir, {recursive: true, force: true}); }
});

// GH-31 AC-4: preserve either existing evidence file when reusing a prefix.
test('existing evidence is never overwritten', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'gh31-evidence-'));
  const fake = join(dir, 'playwright.mjs');
  const runner = fileURLToPath(new URL('./browser-validation.mjs', import.meta.url));
  try {
    await writeFile(fake, `export const chromium = {launch: async () => ({version: () => 'test', close: async () => {},
        newPage: async () => ({exposeFunction: async () => {}, goto: async () => {},
          locator: () => ({waitFor: async () => {}, innerText: async () => 'PASS', getAttribute: async () => 'passed'}),
          evaluate: async () => ({}), screenshot: async () => Buffer.from('new screenshot')})})};`);
    for (const present of [['png'], ['json'], ['png', 'json']]) {
      const prefix = join(dir, present.join('-'));
      for (const extension of present) await writeFile(`${prefix}.${extension}`, `original ${extension}`);
      const result = spawnSync(process.execPath, [runner, 'unused-browser', fake, prefix], {encoding: 'utf8', timeout: 15000});
      assert.notEqual(result.status, 0, `existing ${present} must reject`);
      for (const extension of present) assert.equal(await readFile(`${prefix}.${extension}`, 'utf8'), `original ${extension}`);
      for (const extension of ['png', 'json'].filter(value => !present.includes(value))) {
        await assert.rejects(readFile(`${prefix}.${extension}`), {code: 'ENOENT'});
      }
    }
    const fresh = join(dir, 'fresh');
    const result = spawnSync(process.execPath, [runner, 'unused-browser', fake, fresh], {encoding: 'utf8', timeout: 15000});
    assert.equal(result.status, 0, result.stderr);
    assert.equal(await readFile(`${fresh}.png`, 'utf8'), 'new screenshot');
    assert.equal(JSON.parse(await readFile(`${fresh}.json`, 'utf8')).status, 'passed');
  } finally { await rm(dir, {recursive: true, force: true}); }
});

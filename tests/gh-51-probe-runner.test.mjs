import test from 'node:test';
import assert from 'node:assert/strict';
import {mkdtempSync, rmSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import * as runner from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-15 AC-16: probe runs each group in attempt order and keeps failures', async () => {
  const commands = {
    a: {file: process.execPath, args: ['-e', "process.stdout.write('group-a')"]},
    b: {file: process.execPath, args: ['-e', "process.stderr.write('group-b'); process.exitCode = 7"]},
  };
  const result = await runner.runGh51ProbeBlock(['a', 'b'], 1, commands, {cwd: process.cwd(), timeoutMs: 10000, maxBytes: 1024});
  assert.deepEqual(result.map(item => item.group), ['b', 'a']);
  assert.equal(result[0].status, 'exit-failed');
  assert.equal(result[0].exitCode, 7);
  assert.equal(Buffer.from(result[0].stderrBase64, 'base64').toString(), 'group-b');
  assert.equal(result[1].status, 'ok');
  assert.ok(result.every(item => item.probe === true));
  assert.equal(Buffer.from(result[1].stdoutBase64, 'base64').toString(), 'group-a');
});

test('GH-51 AC-16: probe bounds stderr separately', async () => {
  const command = {file: process.execPath, args: ['-e', "process.stderr.write('y'.repeat(4096))"]};
  const result = await runner.runGh51ProbeBlock(['a', 'b'], 0, {a: command, b: command}, {cwd: process.cwd(), timeoutMs: 10000, maxBytes: 64});
  for (const item of result) {
    assert.equal(item.status, 'output-limit');
    assert.equal(Buffer.from(item.stderrBase64, 'base64').length, 64);
  }
});

test('GH-51 AC-16: synchronous spawn failure preserves preceding group', async t => {
  if (process.platform !== 'win32') { t.skip('Windows command scripts exercise synchronous spawn failure'); return; }
  const dir = mkdtempSync(join(tmpdir(), 'gh51-spawn-'));
  try {
    const script = join(dir, 'test.cmd');
    writeFileSync(script, '@exit /b 0\r\n');
    const commands = {a: {file: process.execPath, args: ['-e', "process.stdout.write('ok')"]}, b: {file: script, args: []}};
    const result = await runner.runGh51ProbeBlock(['a', 'b'], 0, commands, {cwd: dir, timeoutMs: 10000, maxBytes: 1024});
    assert.equal(result[0].status, 'ok');
    assert.equal(Buffer.from(result[0].stdoutBase64, 'base64').toString(), 'ok');
    assert.equal(result[1].status, 'spawn-error');
    assert.equal(result[1].errorCode, 'EINVAL');
    assert.equal(result[0].probe, true);
    assert.equal(result[1].probe, true);
  } finally { rmSync(dir, {recursive: true, force: true}); }
});

test('GH-51 AC-16: probe records a bounded output failure', async () => {
  const command = {file: process.execPath, args: ['-e', "process.stdout.write('x'.repeat(4096))"]};
  const result = await runner.runGh51ProbeBlock(['a', 'b'], 0, {a: command, b: command}, {cwd: process.cwd(), timeoutMs: 10000, maxBytes: 64});
  for (const item of result) {
    assert.equal(item.status, 'output-limit');
    assert.equal(Buffer.from(item.stdoutBase64, 'base64').length, 64);
  }
});

test('GH-51 AC-16: probe records timeout and spawn errors', async () => {
  const commands = {
    a: {file: process.execPath, args: ['-e', 'setInterval(() => {}, 1000)']},
    b: {file: 'gh51-executable-that-does-not-exist', args: []},
  };
  const result = await runner.runGh51ProbeBlock(['a', 'b'], 0, commands, {cwd: process.cwd(), timeoutMs: 500, maxBytes: 1024});
  assert.equal(result[0].status, 'timeout');
  assert.equal(result[1].status, 'spawn-error');
  assert.equal(result[1].errorCode, 'ENOENT');
  await assert.rejects(runner.runGh51ProbeBlock(['a', 'b'], 0, {a: commands.a}, {cwd: process.cwd(), timeoutMs: 500, maxBytes: 1024}), /command/i);
});

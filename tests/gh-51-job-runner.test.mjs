import test from 'node:test';
import assert from 'node:assert/strict';
import {execFileSync} from 'node:child_process';
import {runGh51Isolated, startGh51Isolated, gh51JobRunnerPath} from '../tools/gh51-job-process.mjs';

const windows = process.platform === 'win32';
const child = mode => ({file: process.execPath, args: ['tests/fixtures/gh51-job/child.mjs', mode]});
const options = {cwd: process.cwd(), timeoutMs: 5000, maxBytes: 1024};
const alive = pid => { try { process.kill(pid, 0); return true; } catch (error) { return error.code === 'EPERM'; } };
const reported = result => JSON.parse(Buffer.from(result.stdoutBase64, 'base64').toString('utf8').trim().split('\n')[0]).pids;

if (windows) {
  test.before(() => { execFileSync('dotnet', ['build', 'tools/gh51-job-runner', '-c', 'Release', '--disable-build-servers', '-v', 'quiet'], {stdio: 'inherit'}); });
}

// GH-51 AC-4 AC-5 (ADR 0005): each group runs in its own job and the job drains before the next group.
test('GH-51 AC-4: a normal exit drains the job and keeps the output', {skip: !windows}, async () => {
  const result = await runGh51Isolated(gh51JobRunnerPath, child('exit'), options);
  assert.equal(result.status, 'ok');
  assert.equal(result.exitCode, 0);
  assert.equal(result.childInJob, true);
  assert.equal(result.treeCleanup, 'confirmed');
  assert.equal(result.activeProcesses, 0);
  assert.equal(result.lingeringTerminated, 0);
  assert.ok(result.processIds.length >= 2);
  for (const pid of reported(result)) assert.equal(alive(pid), false);
});

test('GH-51 AC-4: descendants left after the root exits are terminated and counted', {skip: !windows}, async () => {
  const result = await runGh51Isolated(gh51JobRunnerPath, child('orphan'), options);
  assert.equal(result.status, 'ok');
  assert.equal(result.treeCleanup, 'confirmed');
  assert.ok(result.lingeringTerminated >= 1);
  for (const pid of reported(result)) assert.equal(alive(pid), false);
});

test('GH-51 AC-4: a timeout terminates the whole job', {skip: !windows}, async () => {
  const result = await runGh51Isolated(gh51JobRunnerPath, child('hang'), {...options, timeoutMs: 1500});
  assert.equal(result.status, 'timeout');
  assert.equal(result.treeCleanup, 'confirmed');
  for (const pid of reported(result)) assert.equal(alive(pid), false);
});

test('GH-51 AC-16: output beyond the limit stops the job and is truncated', {skip: !windows}, async () => {
  const result = await runGh51Isolated(gh51JobRunnerPath, child('flood'), options);
  assert.equal(result.status, 'output-limit');
  assert.equal(result.treeCleanup, 'confirmed');
  assert.equal(Buffer.from(result.stdoutBase64, 'base64').length, 1024);
  assert.equal(result.stdoutTruncated, true);
});

test('GH-51 AC-16: a failing child keeps its exit code and stderr', {skip: !windows}, async () => {
  const result = await runGh51Isolated(gh51JobRunnerPath, child('fail'), options);
  assert.equal(result.status, 'exit-failed');
  assert.equal(result.exitCode, 3);
  assert.equal(Buffer.from(result.stderrBase64, 'base64').toString('utf8'), 'failed\n');
  assert.equal(result.treeCleanup, 'confirmed');
});

test('GH-51 AC-16: a missing executable is a spawn error', {skip: !windows}, async () => {
  const result = await runGh51Isolated(gh51JobRunnerPath, {file: 'C:\missing\gh51-none.exe', args: []}, options);
  assert.equal(result.status, 'spawn-error');
  assert.equal(result.treeCleanup, 'not-started');
});

test('GH-51 AC-4: closing the controller pipe terminates the job', {skip: !windows}, async () => {
  const run = startGh51Isolated(gh51JobRunnerPath, child('hang'), {...options, timeoutMs: 60000});
  const pids = await run.waitForProcesses(2);
  run.closeControl();
  const result = await run.result;
  assert.equal(result.status, 'controller-closed');
  assert.equal(result.treeCleanup, 'confirmed');
  for (const pid of pids) assert.equal(alive(pid), false);
});

test('GH-51 AC-4: killing the runner closes the job and its processes', {skip: !windows}, async () => {
  const run = startGh51Isolated(gh51JobRunnerPath, child('hang'), {...options, timeoutMs: 60000});
  const pids = await run.waitForProcesses(2);
  run.killRunner();
  const result = await run.result;
  assert.equal(result.status, 'runner-failed');
  assert.equal(result.treeCleanup, 'unverified');
  await new Promise(resolve => setTimeout(resolve, 500));
  for (const pid of pids) assert.equal(alive(pid), false);
});

test('GH-51 AC-16: invalid options are rejected before starting', async () => {
  await assert.rejects(runGh51Isolated('runner.exe', child('exit'), {...options, timeoutMs: 0}), /Invalid/);
  await assert.rejects(runGh51Isolated('runner.exe', {file: '', args: []}, options), /Invalid/);
});

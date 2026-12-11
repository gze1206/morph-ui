import test from 'node:test';
import assert from 'node:assert/strict';
import {execFileSync, spawnSync} from 'node:child_process';
import {existsSync, linkSync, mkdtempSync, symlinkSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {runGh51Isolated, startGh51Isolated, gh51JobRunnerPath} from '../tools/gh51-job-process.mjs';

const windows = process.platform === 'win32';
const child = mode => ({file: process.execPath, args: ['tests/fixtures/gh51-job/child.mjs', mode]});
const options = {cwd: process.cwd(), timeoutMs: 5000, maxBytes: 1024};
const alive = pid => { try { process.kill(pid, 0); return true; } catch (error) { return error.code === 'EPERM'; } };
const reported = result => JSON.parse(Buffer.from(result.stdoutBase64, 'base64').toString('utf8').trim().split('\n')[0]).pids;

if (windows) {
  test.before(() => { execFileSync('dotnet', ['build', 'tools/gh51-job-runner', '-c', 'Release', '--disable-build-servers', '-v', 'quiet'], {stdio: 'inherit'}); });
}

// ADR 0005 (GH-51 group isolation): each group runs in its own job and the job drains before the next group.
test('ADR 0005: a normal exit drains the job and keeps the output', {skip: !windows}, async () => {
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

test('ADR 0005: descendants left after the root exits are terminated and counted', {skip: !windows}, async () => {
  const result = await runGh51Isolated(gh51JobRunnerPath, child('orphan'), options);
  assert.equal(result.status, 'ok-lingering');
  assert.equal(result.treeCleanup, 'confirmed');
  assert.ok(result.lingeringTerminated >= 1);
  for (const pid of reported(result)) assert.equal(alive(pid), false);
});

test('ADR 0005: a timeout terminates the whole job', {skip: !windows}, async () => {
  const result = await runGh51Isolated(gh51JobRunnerPath, child('hang'), {...options, timeoutMs: 1500});
  assert.equal(result.status, 'timeout');
  assert.equal(result.treeCleanup, 'confirmed');
  for (const pid of reported(result)) assert.equal(alive(pid), false);
});

test('ADR 0005: output beyond the limit stops the job and is truncated', {skip: !windows}, async () => {
  const result = await runGh51Isolated(gh51JobRunnerPath, child('flood'), options);
  assert.equal(result.status, 'output-limit');
  assert.equal(result.treeCleanup, 'confirmed');
  assert.equal(Buffer.from(result.stdoutBase64, 'base64').length, 1024);
  assert.equal(result.stdoutTruncated, true);
});

test('ADR 0005: a failing child keeps its exit code and stderr', {skip: !windows}, async () => {
  const result = await runGh51Isolated(gh51JobRunnerPath, child('fail'), options);
  assert.equal(result.status, 'exit-failed');
  assert.equal(result.exitCode, 3);
  assert.equal(Buffer.from(result.stderrBase64, 'base64').toString('utf8'), 'failed\n');
  assert.equal(result.treeCleanup, 'confirmed');
});

test('ADR 0005: a missing executable is a spawn error', {skip: !windows}, async () => {
  const result = await runGh51Isolated(gh51JobRunnerPath, {file: join(tmpdir(), 'gh51-missing', 'none.exe'), args: []}, options);
  assert.equal(result.status, 'spawn-error');
  assert.equal(result.treeCleanup, 'not-started');
});

// CI temp directories can be 8.3 short names (RUNNER~1); the path check must not expand or reject them.
test('ADR 0005: an executable path given by its short name is accepted', {skip: !windows}, async t => {
  const dir = mkdtempSync(join(tmpdir(), 'gh51-long-directory-name-'));
  const short = execFileSync('cmd', ['/d', '/c', `for %I in ("${dir}") do @echo %~sI`], {encoding: 'utf8', windowsVerbatimArguments: true}).trim();
  if (!short.includes('~')) { t.skip('8.3 names are disabled on this volume'); return; }
  const result = await runGh51Isolated(gh51JobRunnerPath, {file: join(short, 'none.exe'), args: []}, options);
  assert.equal(result.status, 'spawn-error');
  assert.equal(result.treeCleanup, 'not-started');
});

test('ADR 0005: closing the controller pipe terminates the job', {skip: !windows}, async () => {
  const run = startGh51Isolated(gh51JobRunnerPath, child('hang'), {...options, timeoutMs: 60000});
  const pids = await run.waitForProcesses(2);
  run.closeControl();
  const result = await run.result;
  assert.equal(result.status, 'controller-closed');
  assert.equal(result.treeCleanup, 'confirmed');
  for (const pid of pids) assert.equal(alive(pid), false);
});

test('ADR 0005: killing the runner closes the job and its processes', {skip: !windows}, async () => {
  const run = startGh51Isolated(gh51JobRunnerPath, child('hang'), {...options, timeoutMs: 60000});
  const pids = await run.waitForProcesses(2);
  run.killRunner();
  const result = await run.result;
  assert.equal(result.status, 'runner-failed');
  assert.equal(result.treeCleanup, 'unverified');
  await new Promise(resolve => setTimeout(resolve, 500));
  for (const pid of pids) assert.equal(alive(pid), false);
});

test('ADR 0005: invalid options are rejected before starting', async () => {
  await assert.rejects(runGh51Isolated('runner.exe', child('exit'), {...options, timeoutMs: 0}), /Invalid/);
  await assert.rejects(runGh51Isolated('runner.exe', {file: '', args: []}, options), /Invalid/);
});

test('ADR 0005: batch files and relative executables are rejected before anything runs', {skip: !windows}, async () => {
  const dir = mkdtempSync(join(tmpdir(), 'gh51-batch-'));
  const marker = join(dir, 'injected.txt');
  for (const name of ['run.cmd', 'run.bat', 'RUN.CMD', 'run.bat.']) {
    const script = join(dir, name.replace(/\.$/, ''));
    writeFileSync(script, '@echo off\r\necho %1\r\n');
    const injection = `x" & echo INJECTED> "${marker}" & rem`;
    await assert.rejects(runGh51Isolated(gh51JobRunnerPath, {file: join(dir, name), args: [injection]}, options), /Invalid job command/);
    const direct = spawnSync('dotnet', [gh51JobRunnerPath, '--timeout-ms', '5000', '--max-bytes', '1024', '--cwd', dir, '--', join(dir, name), injection], {encoding: 'utf8'}).stdout;
    const result = JSON.parse(direct.trim().split('\n').at(-1));
    assert.equal(result.status, 'usage-error', name);
    assert.equal(result.treeCleanup, 'not-started');
  }
  assert.equal(existsSync(marker), false);
  await assert.rejects(runGh51Isolated(gh51JobRunnerPath, {file: 'node.exe', args: []}, options), /Invalid job command/);
});

test('ADR 0005: the runner rejects unknown or unpaired options', {skip: !windows}, () => {
  for (const args of [['--bogus', '1', '--timeout-ms', '5000', '--max-bytes', '10', '--cwd', '.'], ['stray', '--timeout-ms', '5000', '--max-bytes', '10', '--cwd', '.'],
    ['--timeout-ms', '5000', '--max-bytes', '2147483000', '--cwd', '.']]) {
    const output = spawnSync('dotnet', [gh51JobRunnerPath, ...args, '--', process.execPath, '-e', '0'], {encoding: 'utf8'}).stdout;
    assert.equal(JSON.parse(output.trim().split('\n').at(-1)).status, 'usage-error', args.join(' '));
  }
});

test('ADR 0005: the result reports the job total so missed process IDs are visible', {skip: !windows}, async () => {
  const result = await runGh51Isolated(gh51JobRunnerPath, child('exit'), options);
  assert.ok(Number.isInteger(result.totalProcesses));
  assert.ok(result.totalProcesses >= result.processIds.length);
});

// Review round 2: Windows normalizes the path before it decides how to run it, so a check on the raw string is bypassed.
test('ADR 0005: paths that normalize to a batch file, streams and non-executables are rejected', {skip: !windows}, async () => {
  const dir = mkdtempSync(join(tmpdir(), 'gh51-normalize-'));
  const marker = join(dir, 'injected.txt');
  writeFileSync(join(dir, 'e.bat'), '@echo off\r\necho %*\r\n');
  writeFileSync(join(dir, 'e.txt'), 'text');
  const injection = `x" & echo INJECTED> "${marker}" & rem`;
  const raw = String.raw;
  const files = [raw`e.bat\.`, 'e.bat/.', raw`e.bat\x\..`, raw`e.bat\.\.`, 'e.bat::$DATA', 'e.exe:s', 'e.txt', 'e.com', 'e', raw`x\..\e.exe`, 'e.exe.', 'e.exe ']
    .map(name => `${dir}\\${name}`)
    .concat([`\\\\?\\${dir}\\e.bat`, raw`\\localhost\C$\e.exe`, `${dir.replaceAll('\\', '/')}/e.exe`]);
  for (const file of files) {
    await assert.rejects(runGh51Isolated(gh51JobRunnerPath, {file, args: [injection]}, options), /Invalid job command/, file);
    const direct = spawnSync('dotnet', [gh51JobRunnerPath, '--timeout-ms', '5000', '--max-bytes', '1024', '--cwd', dir, '--', file, injection], {encoding: 'utf8', input: ''}).stdout;
    const result = JSON.parse(direct.trim().split('\n').at(-1));
    assert.equal(result.status, 'usage-error', file);
    assert.equal(result.treeCleanup, 'not-started', file);
  }
  assert.equal(existsSync(marker), false);
});

// Review round 3: an .exe name that links to a batch file is not run as a batch file.
test('ADR 0005: an .exe link to a batch file does not run the batch file', {skip: !windows}, async () => {
  const dir = mkdtempSync(join(tmpdir(), 'gh51-link-'));
  const marker = join(dir, 'injected.txt');
  const batch = join(dir, 'e.bat');
  writeFileSync(batch, `@echo off\r\necho INJECTED> "${marker}"\r\n`);
  const links = [join(dir, 'hard.exe')];
  linkSync(batch, links[0]);
  try { symlinkSync(batch, join(dir, 'soft.exe')); links.push(join(dir, 'soft.exe')); } catch (error) { if (error.code !== 'EPERM') throw error; }
  for (const file of links) {
    const result = await runGh51Isolated(gh51JobRunnerPath, {file, args: []}, options);
    assert.notEqual(result.status, 'ok', file);
    assert.equal(existsSync(marker), false, file);
  }
});

import {spawn, execFile} from 'node:child_process';
import {gh51BlockOrder} from './phase2-benchmark.mjs';
import {createHash} from 'node:crypto';
import {readFile} from 'node:fs/promises';
import {fileURLToPath} from 'node:url';
import {join} from 'node:path';
import {gh51JobRunnerPath, runGh51Isolated, validateGh51Isolated} from './gh51-job-process.mjs';

async function stopTree(child) {
  if (!child.pid) return {confirmed: false, reason: 'missing-pid'};
  if (process.platform === 'win32') {
    const taskkill = process.env.SystemRoot ? process.env.SystemRoot + '\\System32\\taskkill.exe' : 'taskkill.exe';
    return await new Promise(resolve => {
      try {
        execFile(taskkill, ['/PID', String(child.pid), '/T', '/F'], {timeout: 10000, windowsHide: true}, (error, _stdout, stderr) =>
          resolve(error ? {confirmed: false, reason: `taskkill:${error.code ?? 'error'} ${String(stderr).trim().slice(0, 256)}`} : {confirmed: true, reason: null}));
      } catch (error) { resolve({confirmed: false, reason: `taskkill:${error.code ?? 'error'}`}); }
    });
  }
  try { process.kill(-child.pid, 'SIGKILL'); } catch (error) { if (error.code !== 'ESRCH') return {confirmed: false, reason: `kill:${error.code}`}; }
  for (let i = 0; i < 40; i++) {
    try { process.kill(-child.pid, 0); }
    catch (error) { return {confirmed: error.code === 'ESRCH', reason: error.code === 'ESRCH' ? null : `probe:${error.code}`}; }
    await new Promise(resolve => setTimeout(resolve, 50));
  }
  return {confirmed: false, reason: 'process-group-still-present'};
}

// Pilot process execution only. A failed cleanup prevents subsequent groups.
export async function runGh51PilotTreeBlock(groups, blockIndex, commands, options) {
  const order = gh51BlockOrder(groups, blockIndex);
  if (!options || typeof options.cwd !== 'string' || !options.cwd || !Number.isSafeInteger(options.timeoutMs) ||
      options.timeoutMs < 1 || options.timeoutMs > 120000 || !Number.isSafeInteger(options.maxBytes) ||
      options.maxBytes < 1 || options.maxBytes > 1048576) throw new Error('Invalid pilot process options');
  const specs = order.map(group => {
    const command = Object.hasOwn(commands ?? {}, group) ? commands[group] : null;
    if (!command || typeof command.file !== 'string' || !command.file || command.file.includes('\0') ||
        !Array.isArray(command.args) || command.args.some(x => typeof x !== 'string' || x.includes('\0'))) throw new Error('Invalid pilot command');
    return {group, file: command.file, args: [...command.args]};
  });
  async function run(spec) {
    return await new Promise(resolve => {
      let child;
      try { child = spawn(spec.file, spec.args, {cwd: options.cwd, env: options.env, shell: false, windowsHide: true,
        detached: process.platform !== 'win32', stdio: ['ignore', 'pipe', 'pipe']}); }
      catch (error) { resolve({probe: true, group: spec.group, status: 'spawn-error', exitCode: null, signal: null,
        errorCode: error.code ?? 'unknown', stdoutBase64: '', stderrBase64: '', treeCleanup: 'not-started'}); return; }
      const chunks = {stdout: [], stderr: []}, lengths = {stdout: 0, stderr: 0};
      let forced = null, errorCode = null, cleanup, watchdog, settled = false;
      function stop(status) {
        if (forced) return;
        forced = status;
        cleanup = stopTree(child).then(result => { if (!result.confirmed) { try { child.kill('SIGKILL'); } catch {} } return result; });
        watchdog = setTimeout(() => {
          child.stdout.destroy();
          child.stderr.destroy();
          child.unref();
          finish(null, null, {confirmed: false, reason: 'cleanup-timeout'});
        }, 15000);
      }
      const timer = setTimeout(() => stop('timeout'), options.timeoutMs);
      for (const stream of ['stdout', 'stderr']) child[stream].on('data', chunk => {
        const remaining = options.maxBytes - lengths[stream];
        if (remaining > 0) { const part = chunk.subarray(0, remaining); chunks[stream].push(part); lengths[stream] += part.length; }
        if (chunk.length > remaining) stop('output-limit');
      });
      child.on('error', error => { errorCode = error.code ?? 'unknown'; if (!forced) forced = 'spawn-error'; });
      async function finish(exitCode, signal, override) {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        clearTimeout(watchdog);
        const cleanupResult = override ?? (cleanup ? await cleanup : null);
        const treeCleanup = cleanupResult ? (cleanupResult.confirmed ? 'confirmed' : 'unverified') : forced === 'spawn-error' ? 'not-started' : 'collector-exited';
        resolve({probe: true, group: spec.group, status: forced ?? (exitCode === 0 ? 'ok' : 'exit-failed'), exitCode, signal,
          errorCode, stdoutBase64: Buffer.concat(chunks.stdout).toString('base64'), stderrBase64: Buffer.concat(chunks.stderr).toString('base64'),
          treeCleanup, treeCleanupError: cleanupResult?.reason ?? null});
      }
      child.on('close', (exitCode, signal) => { void finish(exitCode, signal); });
    });
  }
  const records = [];
  let stopReason = null;
  for (const spec of specs) {
    if (stopReason) {
      records.push({probe: true, group: spec.group, status: 'not-run', exitCode: null, signal: null, errorCode: stopReason,
        stdoutBase64: '', stderrBase64: '', treeCleanup: 'not-started'});
      continue;
    }
    const result = await run(spec);
    records.push(result);
    if (result.treeCleanup === 'unverified' || result.status === 'exit-failed') stopReason = 'prior-tree-unverified';
  }
  return records;
}

// ADR 0005: each group runs in its own Windows job. The job is drained before the next group starts; only a cleanup
// the helper did not confirm stops the block, because a confirmed drain leaves no process from the failed group.
export async function runGh51PilotJobBlock(groups, blockIndex, commands, options) {
  const order = gh51BlockOrder(groups, blockIndex);
  if (!options || typeof options.cwd !== 'string' || !options.cwd || !Number.isSafeInteger(options.timeoutMs) ||
      options.timeoutMs < 1 || options.timeoutMs > 120000 || !Number.isSafeInteger(options.maxBytes) ||
      options.maxBytes < 1 || options.maxBytes > 1048576) throw new Error('Invalid pilot process options');
  const specs = order.map(group => {
    const command = Object.hasOwn(commands ?? {}, group) ? commands[group] : null;
    if (!command || typeof command.file !== 'string' || !Array.isArray(command.args)) throw new Error('Invalid pilot command');
    return {group, file: command.file, args: [...command.args]};
  });
  const jobOptions = {cwd: options.cwd, timeoutMs: options.timeoutMs, maxBytes: options.maxBytes, env: options.env};
  // Every command is checked before the first group starts, so a bad later command cannot leave a half-run block.
  for (const spec of specs) validateGh51Isolated(gh51JobRunnerPath, {file: spec.file, args: spec.args}, jobOptions);
  const records = [];
  let stopReason = null;
  for (const spec of specs) {
    if (stopReason) {
      records.push({group: spec.group, status: 'not-run', exitCode: null, errorCode: stopReason,
        stdoutBase64: '', stderrBase64: '', treeCleanup: 'not-started'});
      continue;
    }
    const result = await runGh51Isolated(gh51JobRunnerPath, {file: spec.file, args: spec.args}, jobOptions);
    records.push({group: spec.group, ...result});
    if (result.treeCleanup !== 'confirmed' && result.treeCleanup !== 'not-started') stopReason = 'prior-job-unverified';
  }
  return records;
}

const run = (file, args) => new Promise((resolve, reject) => {
  execFile(file, args, {encoding: 'utf8', windowsHide: true}, (error, stdout) => error ? reject(error) : resolve(stdout));
});

// The dotnet host that `dotnet <dll>` resolves from PATH, and the host version it reports.
async function dotnetHost() {
  const path = (await run('where.exe', ['dotnet'])).split(/\r?\n/).find(Boolean)?.trim() ?? null;
  const info = await run('dotnet', ['--info']);
  const host = /^Host:\s*\n((?:[ \t]+.*\n?)+)/m.exec(info.replace(/\r\n/g, '\n'))?.[1] ?? '';
  const field = name => new RegExp(`^\\s*${name}:\\s*(\\S+)`, 'm').exec(host)?.[1] ?? null;
  return {path, version: field('Version'), commit: field('Commit')};
}

// Identity of the isolation the block used, for the evidence file: the helper build output, its source and the
// wrapper, plus the dotnet host. The block computes it again afterwards and compares.
export async function gh51PilotIsolation() {
  if (process.platform !== 'win32') return {method: 'process-tree'};
  const hash = async path => createHash('sha256').update(await readFile(path)).digest('hex');
  const output = join(gh51JobRunnerPath, '..');
  const source = fileURLToPath(new URL('./gh51-job-runner/', import.meta.url));
  let runnerSha256;
  try { runnerSha256 = await hash(gh51JobRunnerPath); } catch (error) {
    if (error.code === 'ENOENT') throw new Error('The Windows job helper is not built: run dotnet build tools/gh51-job-runner -c Release');
    throw error;
  }
  return {method: 'windows-job', runnerPath: gh51JobRunnerPath, runnerSha256,
    runtimeConfigSha256: await hash(join(output, 'Gh51JobRunner.runtimeconfig.json')),
    depsSha256: await hash(join(output, 'Gh51JobRunner.deps.json')),
    sourceSha256: {'Program.cs': await hash(join(source, 'Program.cs')), 'Gh51JobRunner.csproj': await hash(join(source, 'Gh51JobRunner.csproj'))},
    wrapperSha256: await hash(fileURLToPath(new URL('./gh51-job-process.mjs', import.meta.url))),
    dotnetHost: await dotnetHost()};
}

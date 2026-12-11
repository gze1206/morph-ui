import {spawn} from 'node:child_process';
import {fileURLToPath} from 'node:url';
import path from 'node:path';

// Built by `dotnet build tools/gh51-job-runner -c Release` and run with the `dotnet` host on PATH,
// the same SDK the repository builds with. Windows only (ADR 0005).
export const gh51JobRunnerPath = fileURLToPath(new URL('./gh51-job-runner/bin/Release/net11.0/Gh51JobRunner.dll', import.meta.url));

const protocol = 1;
// The runner has its own limit; this margin only covers a runner that stops responding.
const runnerGraceMs = 30000;

// Throws for a runner path, command or options the helper would not accept; nothing is started.
export function validateGh51Isolated(runner, command, options) {
  if (typeof runner !== 'string' || !runner || runner.includes('\0')) throw new Error('Invalid job runner path');
  // Batch files run through cmd.exe, whose quoting differs from CommandLineToArgvW, so arguments could
  // become commands. Windows normalizes the path before deciding how to run it, so only a local drive path
  // already in normal form and ending in .exe is accepted (the runner checks again and runs that exact string).
  const executable = file => /^[a-z]:\\/i.test(file) && file.indexOf(':', 2) < 0 && !/[\u0000-\u001f/"*?<>|]/.test(file) &&
    file.split('\\').every(segment => segment.length > 0 && !/[. ]$/.test(segment)) &&
    path.win32.normalize(file) === file && /\.exe$/i.test(file);
  if (!command || typeof command.file !== 'string' || !executable(command.file) ||
      !Array.isArray(command.args) || command.args.some(x => typeof x !== 'string' || x.includes('\0'))) throw new Error('Invalid job command');
  if (!options || typeof options.cwd !== 'string' || !options.cwd || !Number.isSafeInteger(options.timeoutMs) ||
      options.timeoutMs < 1 || options.timeoutMs > 600000 || !Number.isSafeInteger(options.maxBytes) ||
      options.maxBytes < 1 || options.maxBytes > 16777216) throw new Error('Invalid job options');
}

// Starts one command in its own job. The result never claims cleanup the runner did not confirm.
export function startGh51Isolated(runner, command, options) {
  validateGh51Isolated(runner, command, options);
  const child = spawn('dotnet', [runner, '--timeout-ms', String(options.timeoutMs), '--max-bytes', String(options.maxBytes), '--cwd', options.cwd,
    '--', command.file, ...command.args], {env: options.env, shell: false, windowsHide: true, stdio: ['pipe', 'pipe', 'pipe']});
  let pending = '', final = null, processes = [], spawnError = null;
  const stderr = [];
  const waiters = [];
  const notify = () => { for (const waiter of [...waiters]) if (processes.length >= waiter.count) { waiters.splice(waiters.indexOf(waiter), 1); waiter.resolve([...processes]); } };
  child.stdout.setEncoding('utf8');
  child.stdout.on('data', chunk => {
    pending += chunk;
    let index;
    while ((index = pending.indexOf('\n')) >= 0) {
      const line = pending.slice(0, index).trim();
      pending = pending.slice(index + 1);
      if (!line) continue;
      let message;
      try { message = JSON.parse(line); } catch { continue; }
      if (message.event === 'processes' && Array.isArray(message.ids)) { processes = message.ids; notify(); }
      else if (message.event === 'result') final = message;
    }
  });
  child.stderr.on('data', chunk => { if (stderr.reduce((n, x) => n + x.length, 0) < 65536) stderr.push(chunk); });
  child.stdin.on('error', () => {});
  child.on('error', error => { spawnError = error; });
  const watchdog = setTimeout(() => child.kill(), options.timeoutMs + runnerGraceMs);
  const result = new Promise(resolve => {
    child.on('close', (code, signal) => {
      clearTimeout(watchdog);
      for (const waiter of waiters.splice(0)) waiter.reject(new Error('Job runner ended before reporting processes'));
      if (final && final.protocol === protocol && typeof final.status === 'string') {
        const {event, protocol: _, ...fields} = final;
        resolve({...fields, runnerExitCode: code});
        return;
      }
      // Without a result line the runner's job handle is closed, but nothing confirmed the job drained.
      resolve({status: spawnError ? 'runner-spawn-error' : 'runner-failed', exitCode: null, runnerExitCode: code, runnerSignal: signal,
        errorCode: spawnError?.code ?? null, treeCleanup: 'unverified', processIds: processes,
        runnerStderr: Buffer.concat(stderr).toString('utf8').slice(0, 4096)});
    });
  });
  return {
    result,
    // Resolves with the job's process IDs once at least `count` have been observed.
    waitForProcesses(count) {
      return new Promise((resolve, reject) => { waiters.push({count, resolve, reject}); notify(); });
    },
    // Closing the controller pipe asks the runner to terminate the job and report.
    closeControl() { child.stdin.end(); },
    killRunner() { child.kill(); },
  };
}

export async function runGh51Isolated(runner, command, options) {
  const run = startGh51Isolated(runner, command, options);
  const result = await run.result;
  return result;
}

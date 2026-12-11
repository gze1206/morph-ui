import {execFileSync} from 'node:child_process';
import {closeSync, mkdirSync, openSync, rmSync, statSync, writeSync} from 'node:fs';
import {dirname} from 'node:path';
import {fileURLToPath} from 'node:url';

const project = fileURLToPath(new URL('./gh51-job-runner', import.meta.url));
const lock = fileURLToPath(new URL('./gh51-job-runner/obj/build.lock', import.meta.url));
const staleMs = 10 * 60 * 1000;
const sleep = ms => Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, ms);

// Builds the Windows job helper (ADR 0005). Test files run in parallel processes, and two builds of the same project
// at once fail with CS2012, so builds hold an exclusive lock file. A lock older than ten minutes is treated as stale.
export function buildGh51JobRunner() {
  let fd;
  mkdirSync(dirname(lock), {recursive: true});
  for (;;) {
    try {
      fd = openSync(lock, 'wx');
      break;
    } catch (error) {
      if (error.code !== 'EEXIST') throw error;
      try { if (Date.now() - statSync(lock).mtimeMs > staleMs) { rmSync(lock, {force: true}); continue; } } catch {}
      sleep(250);
    }
  }
  try {
    writeSync(fd, String(process.pid));
    execFileSync('dotnet', ['build', project, '-c', 'Release', '--disable-build-servers', '-v', 'quiet'], {stdio: 'inherit'});
  } finally {
    closeSync(fd);
    rmSync(lock, {force: true});
  }
}

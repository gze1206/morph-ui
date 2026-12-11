// Test child for the GH-51 job runner. It reports the PIDs it creates on stdout.
import {spawn} from 'node:child_process';

const mode = process.argv[2];
const keep = () => spawn(process.execPath, ['-e', 'setInterval(() => {}, 1000)'], {stdio: 'ignore', windowsHide: true, detached: mode === 'orphan'});
if (mode === 'exit') {
  const child = spawn(process.execPath, ['-e', 'setTimeout(() => {}, 200)'], {stdio: 'ignore', windowsHide: true});
  child.on('exit', () => { process.stdout.write(JSON.stringify({pids: [process.pid, child.pid]}) + '\n'); });
} else if (mode === 'orphan' || mode === 'hang') {
  const child = keep();
  child.unref();
  process.stdout.write(JSON.stringify({pids: [process.pid, child.pid]}) + '\n');
  if (mode === 'hang') setInterval(() => {}, 1000);
} else if (mode === 'flood') {
  process.stdout.write('x'.repeat(4096));
  setInterval(() => {}, 1000);
} else if (mode === 'fail') {
  process.stderr.write('failed\n');
  process.exitCode = 3;
}

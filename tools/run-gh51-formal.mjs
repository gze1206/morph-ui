import {readFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {join} from 'node:path';
import {runGh51FormalRun} from './gh51-formal.mjs';
import {authenticateGh51Registration} from './gh51-registration.mjs';
import {gh51PrivatePaths} from './gh51-public.mjs';

// Node options would apply to this runner, which checks the source and collects the samples.
if (process.execArgv.length) throw new Error(`Formal runner has node options: ${process.execArgv.join(' ')}`);
// Edge and Playwright put profiles and artifacts under the temporary directory, which then shows up in error output.
// Windows needs TEMP and TMP set; elsewhere TMPDIR, when set, must also be outside the home directory.
for (const name of process.platform === 'win32' ? ['TEMP', 'TMP'] : ['TMPDIR']) {
  const value = process.env[name];
  if ((process.platform === 'win32' && !value) || (value && gh51PrivatePaths(value).length)) {
    throw new Error(`${name} must name a neutral directory outside the user profile`);
  }
}
const [planPath, freezePath, runId, outputDir, limitText, ...rest] = process.argv.slice(2);
if (!planPath || !freezePath || !runId || !outputDir || rest.length || (limitText !== undefined && !/^[1-9][0-9]*$/.test(limitText))) {
  throw new Error('Usage: node tools/run-gh51-formal.mjs <plan.json> <freeze.json> <formal-run-id> <output directory> [attempts to start now]');
}
const planBytes = await readFile(planPath);
const freeze = JSON.parse(await readFile(freezePath, 'utf8'));
// A resumed run keeps the start written by its first invocation; GitHub must confirm the registration before it.
let start;
try { start = JSON.parse(await readFile(join(outputDir, 'run.json'), 'utf8')).start; }
catch (error) { if (error.code !== 'ENOENT') throw error; }
start ??= {planId: createHash('sha256').update(planBytes).digest('hex'), timestamp: new Date().toISOString()};
const {evidence: registration} = await authenticateGh51Registration(planBytes, freeze, start);
const result = await runGh51FormalRun({planBytes, freeze, runId, cwd: process.cwd(), outputDir, registration, requireFixed: true, publicCheck: true,
  attemptLimit: limitText === undefined ? Infinity : Number(limitText), start});
console.log(JSON.stringify(result));

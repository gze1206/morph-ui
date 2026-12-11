import {readFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {runGh51PilotBlock} from './gh51-pilot.mjs';
import {authenticateGh51Registration} from './gh51-registration.mjs';
import {gh51PrivatePaths} from './gh51-public.mjs';

// Node options would apply to this runner, which checks the source and collects the samples.
if (process.execArgv.length) throw new Error(`Pilot runner has node options: ${process.execArgv.join(' ')}`);
// Edge and Playwright put profiles and artifacts under the temporary directory, which then shows up in error output.
for (const name of ['TEMP', 'TMP']) {
  if (process.platform === 'win32' && (!process.env[name] || gh51PrivatePaths(process.env[name]).length)) {
    throw new Error(`${name} must name a neutral directory outside the user profile`);
  }
}
const [planPath, freezePath, runId, blockText, output] = process.argv.slice(2);
if (process.argv.length !== 7 || !planPath || !freezePath || !runId || !/^\d+$/.test(blockText ?? '') || !output) {
  throw new Error('Usage: node tools/run-gh51-pilot.mjs <plan.json> <freeze.json> <pilot-run-id> <block-index> <new-output.jsonl>');
}
const planBytes = await readFile(planPath);
const freeze = JSON.parse(await readFile(freezePath, 'utf8'));
const start = {planId: createHash('sha256').update(planBytes).digest('hex'), timestamp: new Date().toISOString()};
// GitHub must confirm the registration before any group starts.
const {evidence: registration} = await authenticateGh51Registration(planBytes, freeze, start);
const result = await runGh51PilotBlock({planBytes, freeze, start, runId, blockIndex: Number(blockText), cwd: process.cwd(), output, registration, requireFixed: true, publicCheck: true});
console.log(JSON.stringify({pilot: true, blockValid: result.blockValid, processesComplete: result.processesComplete,
  start, order: result.order, statuses: result.samples.map(sample => sample.status)}));

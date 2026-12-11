import {readFile} from 'node:fs/promises';
import {createHash} from 'node:crypto';
import {summarizeGh51Run} from './gh51-summary.mjs';

const [planPath, runId, ...paths] = process.argv.slice(2);
if (!planPath || !runId || !paths.length) throw new Error('Usage: node tools/summarize-gh51-run.mjs <plan.json> <run-id> <block.jsonl>...');
const planBytes = await readFile(planPath);
// The hashes are computed here and printed with the summary; a reviewer compares them with the run's evidence.
const files = await Promise.all(paths.map(async path => ({path, sha256: createHash('sha256').update(await readFile(path)).digest('hex')})));
console.log(JSON.stringify(await summarizeGh51Run({planBytes, runId, files}), null, 2));

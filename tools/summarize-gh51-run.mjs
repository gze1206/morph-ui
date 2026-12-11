import {readFile} from 'node:fs/promises';
import {summarizeGh51Run} from './gh51-summary.mjs';

const [planPath, runId, manifestPath, ...rest] = process.argv.slice(2);
if (!planPath || !runId || !manifestPath || rest.length) throw new Error('Usage: node tools/summarize-gh51-run.mjs <plan.json> <run-id> <manifest.json>');
// The manifest lists each block file and its process evidence with the SHA-256 the run recorded:
// [{"path": "block-0.jsonl", "sha256": "...", "processes": {"path": "block-0.jsonl.processes.json", "sha256": "..."}}, ...]
const planBytes = await readFile(planPath);
const files = JSON.parse(await readFile(manifestPath, 'utf8'));
console.log(JSON.stringify(await summarizeGh51Run({planBytes, runId, files}), null, 2));

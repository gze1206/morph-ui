import {readFile} from 'node:fs/promises';
import {summarizeGh51Run} from './gh51-summary.mjs';
import {describeGh51Findings, gh51PublicFindings} from './gh51-public.mjs';

const [planPath, runId, manifestPath, ...rest] = process.argv.slice(2);
if (!planPath || !runId || !manifestPath || rest.length) throw new Error('Usage: node tools/summarize-gh51-run.mjs <plan.json> <run-id> <manifest.json>');
// The manifest lists each block file and its process evidence with the SHA-256 the run recorded:
// [{"path": "block-0.jsonl", "sha256": "...", "processes": {"path": "block-0.jsonl.processes.json", "sha256": "..."}}, ...]
const planBytes = await readFile(planPath);
const files = JSON.parse(await readFile(manifestPath, 'utf8'));
const text = JSON.stringify(await summarizeGh51Run({planBytes, runId, files}), null, 2);
// The summary is committed to the public repository with the evidence; it is not printed if it names a private path.
const findings = gh51PublicFindings(text);
if (findings.length) throw new Error(`Summary names a private path (${describeGh51Findings(findings)})`);
console.log(text);

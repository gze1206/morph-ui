import {readFile} from 'node:fs/promises';
import {decideGh51FormalCandidates, summarizeGh51FormalRun} from './gh51-formal-summary.mjs';
import {describeGh51Findings, gh51PublicFindings} from './gh51-public.mjs';

// Each run is named by its repository path (docs/benchmarks/gh-51/...), read from the current directory.
const [planPath, freezePath, ...runRefs] = process.argv.slice(2);
if (!planPath || !freezePath || !runRefs.length) throw new Error('Usage: node tools/summarize-gh51-formal.mjs <plan.json> <freeze.json> <run directory>...');
const planBytes = await readFile(planPath);
const freeze = JSON.parse(await readFile(freezePath, 'utf8'));
const summaries = [];
for (const runRef of runRefs) summaries.push(await summarizeGh51FormalRun({planBytes, freeze, runDir: runRef, runRef: runRef.replace(/\\/g, '/').replace(/\/$/, '')}));
const text = JSON.stringify({summaries, decision: decideGh51FormalCandidates({planBytes, summaries})}, null, 2);
// The result is committed to the public repository with the evidence; it is not printed if it names a private path.
const findings = gh51PublicFindings(text);
if (findings.length) throw new Error(`Summary names a private path (${describeGh51Findings(findings)})`);
console.log(text);

import {readFile} from 'node:fs/promises';
import {fileURLToPath} from 'node:url';
import {isDeepStrictEqual} from 'node:util';
import {formatGh51WarmPilotSummary, gh51WarmPilotPlanRules, readGh51WarmPilotBlocks, summarizeGh51WarmPilot, verifyGh51WarmPilotSummarizer} from './gh51-warm-pilot.mjs';

// GH-51 AC-15: prints the warm pilot summary and the candidate values the plan's registered rules give.
const [planPath, runId, manifestPath, ...rest] = process.argv.slice(2);
if (!planPath || !runId || !manifestPath || rest.length) throw new Error('Usage: node tools/summarize-gh51-warm-pilot.mjs <plan.json> <run-id> <manifest.json>');
const planBytes = await readFile(planPath);
const plan = JSON.parse(planBytes.toString('utf8'));
// The plan's rules decide the values; this code implements one version of them and refuses any other.
if (!isDeepStrictEqual(plan.rules, gh51WarmPilotPlanRules())) throw new Error('Plan rules are not the registered rules of this code');
// The calculation must be the plan's too: this checkout is clean and its summary code is that of the plan's source commit.
const summarizer = verifyGh51WarmPilotSummarizer(fileURLToPath(new URL('..', import.meta.url)), plan.fixed?.source?.commit);
// The manifest lists each block file and its process evidence with the SHA-256 the run recorded:
// [{"path": "block-0.jsonl", "sha256": "...", "processes": {"path": "block-0.jsonl.processes.json", "sha256": "..."}}, ...]
const files = JSON.parse(await readFile(manifestPath, 'utf8'));
// The result is committed to the public repository; it is not printed if it names a private path.
console.log(formatGh51WarmPilotSummary({summarizer, ...summarizeGh51WarmPilot({plan, blocks: await readGh51WarmPilotBlocks({planBytes, runId, files})})}));

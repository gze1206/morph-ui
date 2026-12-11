import {readFile} from 'node:fs/promises';
import {readGh51WarmPilotBlocks, summarizeGh51WarmPilot} from './gh51-warm-pilot.mjs';
import {describeGh51Findings, gh51PublicFindings} from './gh51-public.mjs';

// GH-51 AC-15: prints the warm pilot summary and the candidate values its registered rules give.
const [planPath, dir, ...rest] = process.argv.slice(2);
if (!planPath || !dir || rest.length) throw new Error('Usage: node tools/summarize-gh51-warm-pilot.mjs <plan.json> <run directory>');
const planBytes = await readFile(planPath);
const plan = JSON.parse(planBytes.toString('utf8'));
const text = JSON.stringify(summarizeGh51WarmPilot({plan, blocks: await readGh51WarmPilotBlocks(planBytes, dir)}), null, 2);
// The result is committed to the public repository; it is not printed if it names a private path.
const findings = gh51PublicFindings(text);
if (findings.length) throw new Error(`Summary names a private path (${describeGh51Findings(findings)})`);
console.log(text);

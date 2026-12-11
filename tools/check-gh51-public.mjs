import {readFile} from 'node:fs/promises';
import {gh51PublicFindings} from './gh51-pilot-plan.mjs';

// Checks plan and evidence files before they are committed to the public repository.
const files = process.argv.slice(2);
if (!files.length) throw new Error('Usage: node tools/check-gh51-public.mjs <file>...');
let failed = false;
for (const file of files) {
  const findings = gh51PublicFindings(await readFile(file, 'utf8'));
  if (findings.length) { failed = true; console.log(`${file}: ${findings.length} private path finding(s)`); }
}
if (failed) process.exit(1);
console.log(`${files.length} file(s) checked: no private paths`);

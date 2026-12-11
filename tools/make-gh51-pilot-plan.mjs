import {writeFile} from 'node:fs/promises';
import {makeGh51PilotPlan} from './gh51-pilot-plan.mjs';

// Run from a clean checkout of the commit to fix, with the node the commands will use.
const [node, browser, playwright, output, ...rest] = process.argv.slice(2);
if (!node || !browser || !playwright || !output || rest.length) {
  throw new Error('Usage: node tools/make-gh51-pilot-plan.mjs <node.exe> <browser.exe> <playwright-core index.mjs> <new-plan.json>');
}
const bytes = await makeGh51PilotPlan({node, browser, playwright});
await writeFile(output, bytes, {flag: 'wx'});
console.log(JSON.stringify({output, bytes: bytes.length}));

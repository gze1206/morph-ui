import {writeFile} from 'node:fs/promises';
import {makeGh51PilotPlan} from './gh51-pilot-plan.mjs';

// Run from a clean checkout of the commit to fix, with the node the commands will use. A warm pilot names its warm-up
// count and the number of blocks: --warmup <n> --attempts <k>.
const usage = 'Usage: node tools/make-gh51-pilot-plan.mjs <node.exe> <browser.exe> <playwright-core index.mjs> <new-plan.json> [--warmup <n> --attempts <k>]';
const [node, browser, playwright, output, ...rest] = process.argv.slice(2);
const options = {};
for (let i = 0; i < rest.length; i += 2) {
  const [name, text] = [rest[i], rest[i + 1]];
  if (!['--warmup', '--attempts'].includes(name) || !/^[1-9][0-9]*$/.test(text ?? '') || Object.hasOwn(options, name)) throw new Error(usage);
  options[name] = Number(text);
}
if (!node || !browser || !playwright || !output || (Object.hasOwn(options, '--warmup') !== Object.hasOwn(options, '--attempts'))) throw new Error(usage);
const bytes = await makeGh51PilotPlan({node, browser, playwright,
  ...(options['--warmup'] ? {cache: 'warm', warmup: options['--warmup'], attempts: options['--attempts']} : {})});
await writeFile(output, bytes, {flag: 'wx'});
console.log(JSON.stringify({output, bytes: bytes.length}));

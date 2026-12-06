import {readFileSync} from 'node:fs';
import {bindingKeys} from '../runtimes/threejs/bindings.js';
const {document, analysis} = JSON.parse(readFileSync(process.argv[2], 'utf8'));
// GH-28 AC-2: compare compiler output with runtime subscriptions.
export function matchesRuntimeIndex(document, analysis) {
  const actual = new Set();
  function visit(node) {
    for (const key of bindingKeys(node.bind)) actual.add(JSON.stringify([key, node.id]));
    for (const child of node.children ?? []) visit(child);
  }
  visit(document.root);
  const compiled = new Set(analysis.map(([key, id]) => JSON.stringify([key, id])));
  return actual.size === compiled.size && [...actual].every(entry => compiled.has(entry));
}
if (!matchesRuntimeIndex(document, analysis)) process.exitCode = 1;

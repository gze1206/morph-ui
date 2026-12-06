import {readFileSync} from 'node:fs';
const {document, analysis} = JSON.parse(readFileSync(process.argv[2], 'utf8'));
// GH-28 AC-2: compare compiler output with runtime subscriptions.
export function matchesRuntimeIndex(document, analysis) { return false; }
if (!matchesRuntimeIndex(document, analysis)) process.exitCode = 1;

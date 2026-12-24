import {readFileSync, writeFileSync, rmSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {randomUUID} from 'node:crypto';
import {join} from 'node:path';

const source=readFileSync('tests/gh-164-pilot-generation-differential.test.mjs','utf8');
const cases=[
 ['launch-error', ' assert.equal(result.error, undefined);', ''],
 ['signal', ' assert.equal(result.signal, null);', ''],
 ['exit-code', ' assert.equal(result.status, 1);', ''],
 ['stdout', " assert.equal(result.stdout, '');", ''],
 ['stderr', " assert.equal(result.stderr, 'invalid-input\\n');", ''],
];
const path=join('tests',`.gh-164-pilot-mutation-${randomUUID()}.test.mjs`);
try {
 for (const [name,before,after] of cases) {
  if (!source.includes(before)) throw new Error(`missing mutation: ${name}`);
  writeFileSync(path,source.replace(before,after));
  const run=spawnSync(process.execPath,['--test','--test-name-pattern=F# 거부 판정',path],{encoding:'utf8',timeout:30000});
  if (run.error || run.signal || run.status!==1 || !run.stdout.includes('Missing expected exception')) throw new Error(`mutation ${name} not detected: ${run.stdout} ${run.stderr}`);
  console.log(`Mutation rejected: ${name}`);
 }
} finally {rmSync(path,{force:true});}

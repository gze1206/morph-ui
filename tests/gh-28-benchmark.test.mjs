import {test} from 'node:test';
import assert from 'node:assert/strict';
import {mkdtempSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';

test('GH-28 AC-6 measurement records its own start and the plan hash', () => {
  const dir = mkdtempSync(join(tmpdir(),'gh28-record-'));
  try {
    const output = join(dir,'run.json');
    const before = Date.now();
    const result = spawnSync(process.execPath,['tools/gh-28-binding-benchmark.mjs',output],{encoding:'utf8',env:{...process.env,MORPH_BENCH_START:'2000-01-01T00:00:00Z'}});
    assert.equal(result.status,0,result.stderr);
    const record = JSON.parse(readFileSync(output,'utf8'));
    const plan = readFileSync('docs/benchmarks/gh-28/plan.md','utf8').replace(/\r\n/g,'\n');
    assert.equal(record.planId,createHash('sha256').update(plan).digest('hex'));
    assert.ok(Date.parse(record.startedUtc) >= before && Date.parse(record.startedUtc) <= Date.now());
    assert.equal(record.samples.length,60);
  } finally { rmSync(dir,{recursive:true,force:true}); }
});

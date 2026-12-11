import test from 'node:test';
import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {readFileSync} from 'node:fs';

const windows = process.platform === 'win32';

// Review round 1 of PR #116: test files that build the job helper may run at the same time; the build is serialized.
test('ADR 0005: concurrent helper builds do not race', {skip: !windows, timeout: 300000}, async () => {
  const build = () => new Promise(resolve => {
    const child = spawn(process.execPath, ['--input-type=module', '-e', "await (await import('./tools/gh51-job-build.mjs')).buildGh51JobRunner();"],
      {cwd: process.cwd(), stdio: ['ignore', 'ignore', 'pipe']});
    let stderr = '';
    child.stderr.on('data', chunk => { stderr += chunk; });
    child.on('close', code => resolve({code, stderr}));
  });
  const results = await Promise.all([build(), build()]);
  for (const result of results) assert.equal(result.code, 0, result.stderr);
});

// The pilot block tests need the helper on Windows, so verify runs them only where the SDK can build it.
test('ADR 0005: verify runs the pilot block tests only where the helper can be built', () => {
  const verify = readFileSync(new URL('../tools/verify.mjs', import.meta.url), 'utf8');
  const evidence = verify.split('\n').find(line => line.includes("run('Phase 2 benchmark evidence'"));
  assert.ok(evidence);
  assert.equal(evidence.includes('gh-51-pilot-block.test.mjs'), false);
  assert.match(verify, /if \(hasSdk \|\| process\.platform !== 'win32'\) run\('GH-51 pilot block', process\.execPath, \['--test', 'tests\/gh-51-job-build\.test\.mjs', 'tests\/gh-51-pilot-block\.test\.mjs'/);
});

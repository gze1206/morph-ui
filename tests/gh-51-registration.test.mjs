import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import * as benchmark from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-14: registration binds plan bytes, commit and UTC start order', () => {
  const bytes = Buffer.from('{"fixture":"inventory-24"}\n');
  const planId = createHash('sha256').update(bytes).digest('hex');
  const commit = 'a'.repeat(40);
  const freeze = {planId, commit, planUrl: 'https://github.com/gze1206/morph-ui/blob/' + commit + '/docs/benchmarks/gh-51/plan.json',
    recordUrl: 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456', timestamp: '2026-12-11T00:00:00Z'};
  const start = {planId, timestamp: '2026-12-11T00:00:01Z'};
  assert.deepEqual(benchmark.verifyGh51Registration(bytes, freeze, start), {fixture: 'inventory-24'});
  assert.throws(() => benchmark.verifyGh51Registration(Buffer.concat([bytes, Buffer.from(' ')]), freeze, start), /plan ID/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, {...freeze, planUrl: freeze.planUrl.replace(commit, 'main')}, start), /plan URL/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, {...freeze, recordUrl: ''}, start), /record URL/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, freeze, {...start, timestamp: freeze.timestamp}), /before/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, freeze, {...start, timestamp: '2026-12-11T09:00:01+09:00'}), /UTC/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, freeze, {...start, timestamp: '2026-02-30T00:00:00Z'}), /UTC/i);
  assert.deepEqual(benchmark.verifyGh51Registration(bytes, freeze, {...start, timestamp: '2026-12-11T00:00:00.001Z'}), {fixture: 'inventory-24'});
  assert.throws(() => benchmark.verifyGh51Registration(bytes, freeze, {...start, planId: '0'.repeat(64)}), /plan ID/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, {...freeze, planId: '0'.repeat(64)}, start), /plan ID/i);
  assert.throws(() => benchmark.verifyGh51Registration('text', freeze, start), /bytes/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, {...freeze, commit: 'main'}, start), /commit/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, {...freeze, planUrl: freeze.planUrl.replace('github.com', 'example.com')}, start), /plan URL/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, {...freeze, planUrl: freeze.planUrl.replace('plan.json', 'README.md')}, start), /plan URL/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, {...freeze, planUrl: freeze.planUrl.replace('plan.json', '')}, start), /plan URL/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, {...freeze, planUrl: freeze.planUrl.replace('https://', 'https://user:pass@')}, start), /plan URL/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, {...freeze, recordUrl: freeze.recordUrl.replace('#issuecomment-456', '')}, start), /record URL/i);
  assert.throws(() => benchmark.verifyGh51Registration(bytes, {...freeze, recordUrl: freeze.recordUrl.replace('https://', 'https://user:pass@')}, start), /record URL/i);
});

test('GH-51 AC-14: plan checkout preserves LF bytes', () => {
  const output = execFileSync('git', ['check-attr', 'eol', '--', 'docs/benchmarks/gh-51/plan.json'], {encoding: 'utf8'});
  assert.match(output, /eol: lf/);
});

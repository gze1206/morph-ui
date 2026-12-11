import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {authenticateGh51Registration} from '../tools/gh51-registration.mjs';

const bytes = Buffer.from('{"kind":"pilot"}\n');
const planId = createHash('sha256').update(bytes).digest('hex');
const commit = 'a'.repeat(40);
const planUrl = `https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/plan.json`;
const recordUrl = 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456';
const freeze = {planId, commit, planUrl, recordUrl, timestamp: '2026-12-11T00:00:00Z'};
const start = {planId, timestamp: '2026-12-11T00:00:01Z'};
const comment = {id: 456, html_url: recordUrl, issue_url: 'https://api.github.com/repos/gze1206/morph-ui/issues/123',
  created_at: freeze.timestamp, updated_at: freeze.timestamp, user: {login: 'gze1206'}, body: `계획 ID ${planId}\n${planUrl}`};
const contents = {type: 'file', path: 'docs/benchmarks/gh-51/plan.json', encoding: 'base64', content: bytes.toString('base64')};

function fakeApi(overrides = {}) {
  const calls = [];
  const responses = {
    'repos/gze1206/morph-ui/issues/comments/456': {...comment, ...overrides.comment},
    [`repos/gze1206/morph-ui/contents/docs/benchmarks/gh-51/plan.json?ref=${commit}`]: {...contents, ...overrides.contents},
  };
  const api = async path => { calls.push(path); if (!(path in responses)) throw new Error(`unexpected ${path}`); return structuredClone(responses[path]); };
  return {api, calls};
}

// GH-51 AC-14: the registration is checked against GitHub's own records, not only the freeze file.
test('GH-51 AC-14: registration is authenticated against the GitHub comment and the plan blob', async () => {
  const {api, calls} = fakeApi();
  const result = await authenticateGh51Registration(bytes, freeze, start, {api});
  assert.deepEqual(result.plan, {kind: 'pilot'});
  assert.equal(result.evidence.planSha256, planId);
  assert.equal(result.evidence.blobSha256, planId);
  assert.deepEqual(result.evidence.comment, {id: 456, url: recordUrl, author: 'gze1206', createdAt: freeze.timestamp, updatedAt: freeze.timestamp,
    bodySha256: createHash('sha256').update(comment.body).digest('hex')});
  assert.equal(result.evidence.raw.comment.body, comment.body);
  assert.equal(calls.length, 2);
});

test('GH-51 AC-14: a registration GitHub does not confirm is rejected', async () => {
  const cases = [
    [{contents: {content: Buffer.from('{"kind":"pilot"} \n').toString('base64')}}, /blob/i],
    [{contents: {type: 'dir'}}, /blob/i],
    [{contents: {encoding: 'none', content: ''}}, /blob/i],
    [{comment: {body: planUrl}}, /plan ID/i],
    [{comment: {body: planId}}, /plan URL/i],
    [{comment: {created_at: '2026-12-11T00:00:02Z', updated_at: '2026-12-11T00:00:02Z'}}, /time/i],
    [{comment: {updated_at: '2026-12-11T00:00:05Z'}}, /edited/i],
    [{comment: {html_url: 'https://github.com/gze1206/morph-ui/pull/124#issuecomment-456'}}, /record URL/i],
    [{comment: {issue_url: 'https://api.github.com/repos/gze1206/morph-ui/issues/124'}}, /record URL/i],
  ];
  for (const [overrides, error] of cases) {
    const {api} = fakeApi(overrides);
    await assert.rejects(authenticateGh51Registration(bytes, freeze, start, {api}), error, JSON.stringify(overrides));
  }
  await assert.rejects(authenticateGh51Registration(bytes, {...freeze, timestamp: start.timestamp}, start, fakeApi()), /before/i);
});

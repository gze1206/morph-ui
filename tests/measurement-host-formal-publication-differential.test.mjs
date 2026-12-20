import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt} from '../tools/gh51-formal.mjs';
import {gh51PublicFindings} from '../tools/gh51-public.mjs';

// GH-164 AC-9: the evidence contract asks for a differential test against the real JS before the publication path is
// used. The archived attempts and their variants go through the real classifyGh51FormalAttempt and, as raw collector
// stdout, through the F# normalization and file builder (tests/formal-publication-differential.fsx). Validity, every
// sample's status and value, and the evidence stop must match. The real gh51PublicFindings and the F# privacy check must
// agree on the private-path corpus. This does not compare readiness, wrapper comparison or file side effects.
const plan = JSON.parse(readFileSync('docs/benchmarks/gh-51/formal-2026-12-14.json'));
const stopCode = {'process cleanup not confirmed': 'cleanup-unconfirmed', 'fixed source, inputs or external files changed': 'fixed-input-changed'};
const encode = text => Buffer.from(text).toString('base64');
const decode = record => Buffer.from(record.stdoutBase64, 'base64').toString('utf8');
const edit = (base, change) => {
  const x = structuredClone(base), r = x.processRecords[0];
  r.stdoutBase64 = encode(change(decode(r)));
  return x;
};
const editData = (base, change) => edit(base, text => { const d = JSON.parse(text); change(d); return JSON.stringify(d); });

function variants(base) {
  const list = [base];
  for (const field of ['warmup', 'replayPass', 'hasPixels', 'frameSha256', 'sourceClean', 'browser', 'sourceCommit']) {
    list.push(editData(base, d => { d[field] = field === 'warmup' ? 999 : field === 'frameSha256' ? 'b'.repeat(64) : field === 'browser' || field === 'sourceCommit' ? 'other' : false; }));
  }
  for (const [status, cleanup] of [['timeout', 'confirmed'], ['spawn-error', 'not-started'], ['output-limit', 'confirmed'], ['runner-error', 'confirmed'], ['not-run', 'unverified'], ['exit-failed', 'unverified'], ['ok', 'unverified']]) {
    const x = structuredClone(base); x.processRecords[0].status = status; x.processRecords[0].treeCleanup = cleanup; list.push(x);
  }
  for (const fixedAfter of [{source: 'dirty', inputs: 'unchanged', external: 'unchanged'}, {source: 'clean', inputs: 'changed', external: 'unchanged'}, {source: 'clean', inputs: 'unchanged', external: 'changed'}, null]) {
    const x = structuredClone(base); x.fixedAfter = fixedAfter; list.push(x);
  }
  { const x = structuredClone(base); x.isolationAfter = 'changed'; list.push(x); }
  { const x = structuredClone(base); x.isolationAfter = 'unverified'; list.push(x); }
  // Collector stdout that JSON.parse or the target check refuses, or reads in a way the F# path must follow.
  for (const change of [
    () => 'invalid JSON', () => '', () => 'null', () => '[]', () => '42', text => '\uFEFF' + text, text => text + 'x', text => text.replace('{', '{"group":"other",'),
    text => '  ' + text + '\n\n', text => text.replace('"group":"pass-off"', '"group":"\\u0070ass-off"'),
  ]) list.push(edit(base, change));
  for (const change of [
    d => { d.group = 'other'; }, d => { delete d.group; }, d => { d.engine = 'godot'; }, d => { d.workload = 'grid'; }, d => { d.stage = 'other'; },
    d => { d.metrics = [1, 2]; }, d => { d.metrics = null; }, d => { d.metrics = 'x'; }, d => { delete d.metrics; },
    d => { d.metrics[plan.metrics[0].name] = -1; }, d => { d.metrics[plan.metrics[0].name] = '2'; }, d => { d.metrics[plan.metrics[0].name] = null; },
    d => { d.metrics[plan.metrics[0].name] = 0; }, d => { delete d.metrics[plan.metrics[1].name]; }, d => { d.metrics[plan.metrics[2].name] = 1e308; },
    d => { d.warmup = '0'; }, d => { d.warmup = 0.0; }, d => { d.warmup = null; }, d => { d.replayPass = 'true'; }, d => { d.hasPixels = 1; },
    d => { d.frameSha256 = d.frameSha256.toUpperCase(); }, d => { d.frameSha256 = null; }, d => { d.frameSha256 = 42; }, d => { d.sourceClean = 'true'; },
  ]) list.push(editData(base, change));
  // Duplicate keys: JSON.parse keeps the last value.
  list.push(edit(base, text => text.replace('{', '{"replayPass":false,')));
  list.push(edit(base, text => text.replace(/}\s*$/, ',"replayPass":false}')));
  // Numbers JSON.parse reads as infinite or negative zero.
  list.push(edit(base, text => text.replace(/"frame-ms":[^,}]+/, '"frame-ms":1e400')));
  list.push(edit(base, text => text.replace(/"frame-ms":[^,}]+/, '"frame-ms":-0')));
  // Every group differs from the archive at once, and the process-tree cleanup rules.
  { const x = structuredClone(base); x.isolation = {method: 'process-tree'}; for (const r of x.processRecords) r.treeCleanup = 'collector-exited'; list.push(x); }
  { const x = structuredClone(base); x.isolation = {method: 'process-tree'}; x.processRecords[0].status = 'exit-failed'; x.processRecords[0].treeCleanup = 'collector-exited'; list.push(x); }
  { const x = structuredClone(base); x.plan = structuredClone(plan); delete x.plan.fixed; x.fixedAfter = null; list.push(x); }
  { const x = editData(base, d => { d.sourceClean = false; d.browser = 'other'; }); x.plan = structuredClone(plan); delete x.plan.fixed; x.fixedAfter = null; list.push(x); }
  { const x = structuredClone(base); for (const r of x.processRecords) { const d = JSON.parse(decode(r)); d.frameSha256 = 'c'.repeat(64); r.stdoutBase64 = encode(JSON.stringify(d)); } list.push(x); }
  { const x = editData(base, d => { d.warmup = 999; d.replayPass = false; }); x.isolationAfter = 'changed'; x.fixedAfter = {source: 'dirty', inputs: 'unchanged', external: 'unchanged'}; list.push(x); }
  return list;
}

const privacyCorpus = (() => {
  const people = [{home: 'C:\\Users\\alice', user: 'alice'}, {home: '/home/bob', user: 'bob'}, {home: 'C:\\Users\\Kim Lee', user: 'Kim Lee'}];
  const texts = [
    'ordinary measurement', 'C:\\Users\\alice\\file', 'c:/users/alice/file', 'C:\\\\Users\\\\alice\\\\x', 'C:%5cUsers%5calice%5cfile', 'C:\\u005cUsers\\u005calice',
    'C:\\\\u005cUsers\\\\u005calice', 'D:\\Users\\someone\\x', '/home/bob/.cache', '/Users/carol/x', 'alice-work', 'ALICE-PC', 'malice', 'alicex', 'bob ran',
    'bob', 'x/bob/y', 'Kim Lee wrote', 'see C:\\Users\\Kim Lee\\x', '{"stdoutBase64":"' + Buffer.from('C:\\Users\\alice\\x').toString('base64') + '"}',
    Buffer.from('C:\\Users\\alice\\x', 'utf16le').toString('base64'), Buffer.from('/home/bob/x').toString('base64'),
    Buffer.from('ordinary text value').toString('base64'), '"' + Buffer.from('C:\\Users\\alice\\x').toString('base64').replace(/(.{8})/, '$1\\n') + '"',
    'home\\users\\x', 'C:\\Users', '\\users\\', 'path=/home/', 'a\\home\\b c', 'C:\\Program Files\\x', 'users\\alice', 'frame-ms', 'alice-ms',
  ];
  return people.flatMap(({home, user}) => texts.map(text => ({home, user, text})));
})();

test('GH-164 F# publication path matches the archived JS on raw collector output', {timeout: 180000}, () => {
  const attempts = [];
  const expected = [];
  for (let attempt = 0; attempt < 6; attempt++) {
    const ev = JSON.parse(readFileSync(`docs/benchmarks/gh-51/formal-20261214a/cold-${attempt}.jsonl.processes.json`));
    const base = {plan, series: plan.series[0], processRecords: ev.processRecords, isolation: ev.isolation, isolationAfter: ev.isolationAfter, fixedAfter: ev.fixedAfter};
    for (const x of variants(base)) {
      const result = classifyGh51FormalAttempt(x.plan, x.series, attempt, x);
      const fixed = x.plan.fixed ? {commit: x.plan.fixed.source.commit, browser: x.plan.fixed.environment.browser.value} : null;
      attempts.push({attempt, groups: plan.groups, metrics: plan.metrics.map(m => m.name), fixed, warmup: x.series.warmup, ...plan.target,
        method: x.isolation.method, isolationAfter: x.isolationAfter, fixedAfter: x.fixedAfter,
        records: x.processRecords.map(({group, status, treeCleanup, stdoutBase64}) => ({group, status, treeCleanup, stdoutBase64}))});
      expected.push({valid: result.blockValid, stop: stopCode[result.stop] ?? null,
        samples: result.samples.map(({group, metric, status, value}) => ({group, metric, status, value: value === undefined ? null : Object.is(value, -0) ? 0 : value}))});
    }
  }
  const privacy = privacyCorpus.map(({home, user, text}) => gh51PublicFindings(text, {home, user}).length ? 'private' : 'public');
  const r = spawnSync('dotnet', ['fsi', 'tests/formal-publication-differential.fsx'], {input: JSON.stringify({attempts, privacy: privacyCorpus}), encoding: 'utf8', timeout: 170000, maxBuffer: 64 * 1024 * 1024});
  assert.equal(r.status, 0, r.stderr);
  const actual = JSON.parse(r.stdout);
  assert.equal(actual.attempts.length, expected.length);
  for (let i = 0; i < expected.length; i++) assert.deepEqual(actual.attempts[i], expected[i], `attempt case ${i}`);
  // Both sides must see some of each, so the corpus checks the rules and not only one answer.
  assert.ok(privacy.includes('private') && privacy.includes('public'));
  for (let i = 0; i < privacy.length; i++) assert.equal(actual.privacy[i], privacy[i], `privacy case ${i}: ${JSON.stringify(privacyCorpus[i])}`);
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {execFileSync} from 'node:child_process';
import {mkdir, mkdtemp, rm, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {buildGh51PilotPlan, gh51PrivatePaths, gh51PublicFindings, makeGh51PilotPlan} from '../tools/gh51-pilot-plan.mjs';
import {gh51CollectorExecutionMode} from '../tools/gh51-pilot.mjs';

const privacy = {home: 'C:\\Users\\alice', user: 'alice'};

// The repository is public: plans and evidence must not carry a local user name or home directory.
test('GH-51 AC-12: private path detection finds user names and home directories in any spelling', () => {
  const found = [
    'C:\\Users\\alice\\AppData\\Local\\mise\\node.exe',
    JSON.stringify({file: 'C:\\Users\\alice\\node.exe'}),
    'c:/users/alice/node.exe',
    'D:\\work\\alice\\repo',
    'C:\\Users\\bob\\node.exe',
    '/home/carol/repo',
    '/Users/dave/repo',
  ];
  for (const text of found) assert.notDeepEqual(gh51PrivatePaths(text, privacy), [], text);
  const clean = ['C:\\gh51\\node\\node.exe', JSON.stringify({file: 'C:\\gh51\\node\\node.exe'}),
    'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe', 'runtimes/threejs/gh51-browser-runner.mjs', 'malice and palace'];
  for (const text of clean) assert.deepEqual(gh51PrivatePaths(text, privacy), [], text);
});

test('GH-51 AC-12: public findings also read base64 process output', () => {
  const evidence = {processRecords: [{stderrBase64: Buffer.from('Error at C:\\Users\\alice\\x.mjs').toString('base64')}], note: 'ok'};
  const findings = gh51PublicFindings(JSON.stringify(evidence), privacy);
  assert.ok(findings.length > 0);
  assert.ok(findings.every(x => x.field === 'stderrBase64'));
  assert.deepEqual(gh51PublicFindings(JSON.stringify({processRecords: [{stderrBase64: Buffer.from('fine').toString('base64')}]}), privacy), []);
});

// Review round 1 of #120 (should 2): encodings a browser, Playwright or a Windows tool may use, and the user name outside a path.
test('GH-51 AC-12: public findings decode UTF-16, percent and unicode escapes, any base64 field and a bare user name', () => {
  const path = 'C:\\Users\\alice\\x.mjs';
  const base64 = (text, encoding = 'utf8') => Buffer.from(text, encoding).toString('base64');
  const found = [
    JSON.stringify({stderrBase64: base64(path, 'utf16le')}),
    JSON.stringify({output: base64(path)}),
    JSON.stringify({stderrBase64: base64(path).replace(/(.{8})/g, '$1\n')}),
    'file:///C%3A%5CUsers%5Calice%5Cx.mjs',
    'C:\\u005cUsers\\u005calice',
    JSON.stringify({note: 'C:\\u005cUsers\\u005calice'}),
    'author alice',
    'host ALICE-PC',
    'D:\\alice-work\\repo',
  ];
  for (const text of found) assert.notDeepEqual(gh51PublicFindings(text, privacy), [], text);
  const clean = ['malice and palace', JSON.stringify({sha256: 'a'.repeat(64), stdoutBase64: base64('{"group":"pass-on"}')}), 'C%3A%5Cgh51%5Cnode'];
  for (const text of clean) assert.deepEqual(gh51PublicFindings(text, privacy), [], text);
});

// GH-51 AC-12 AC-14: the generated pilot plan has the shape the pilot connector accepts and names no private path.
test('GH-51 AC-12: the pilot plan builder fixes commands, metrics, summary and the fixed section', () => {
  const options = {commit: 'a'.repeat(40), node: 'C:\\gh51\\node\\node.exe', browser: 'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
    playwright: 'C:\\gh51\\playwright-core\\index.mjs', inputs: [{path: 'tests/fixtures/phase2/wrappers.json', sha256: 'b'.repeat(64)}],
    external: [{path: 'C:\\gh51\\node\\node.exe', sha256: 'c'.repeat(64)}], host: {os: 'Windows_NT 10.0.26300 x64', cpu: 'CPU', runtime: 'node v22.24.0'},
    browserVersion: '158.0.4370.61', tools: 'playwright-core 1.0.0', attempts: 6, timeoutMs: 60000, privacy};
  const bytes = buildGh51PilotPlan(options);
  const plan = JSON.parse(bytes.toString('utf8'));
  assert.equal(bytes.toString('utf8').endsWith('\n'), true);
  assert.equal(plan.kind, 'pilot');
  assert.deepEqual(plan.target, {engine: 'threejs', workload: 'wrappers', stage: 'display'});
  assert.deepEqual(plan.groups, ['pass-off', 'pass-on', 'manual-optimized']);
  for (const group of plan.groups) {
    assert.deepEqual(plan.commands[group], {file: options.node, args: ['runtimes/threejs/gh51-browser-runner.mjs', options.browser, options.playwright, '-', group]});
  }
  assert.deepEqual(plan.metrics.map(x => [x.name, x.unit, x.direction]), [['prepare-ms', 'ms', 'lower-is-better'], ['first-draw-ms', 'ms', 'lower-is-better'], ['frame-ms', 'ms', 'lower-is-better']]);
  assert.deepEqual(plan.summary, {attempts: 6, comparisons: [{baseline: 'pass-off', candidate: 'pass-on'}, {baseline: 'pass-off', candidate: 'manual-optimized'}]});
  assert.deepEqual(plan.fixed.source, {commit: options.commit});
  assert.deepEqual(plan.fixed.inputs, options.inputs);
  assert.deepEqual(plan.fixed.external, options.external);
  for (const field of ['os', 'cpu', 'runtime']) assert.deepEqual(plan.fixed.environment[field], {status: 'observed', value: options.host[field]});
  assert.deepEqual(plan.fixed.environment.browser, {status: 'observed', value: '158.0.4370.61'});
  assert.deepEqual(plan.fixed.environment.profiler, {status: 'observed', value: 'not-attached'});
  assert.deepEqual(plan.fixed.environment.executionMode, {status: 'observed', value: gh51CollectorExecutionMode});
  assert.equal(plan.fixed.environment.gpu.status, 'unobserved');
  // A private path anywhere in the plan stops generation.
  assert.throws(() => buildGh51PilotPlan({...options, node: 'C:\\Users\\alice\\AppData\\Local\\mise\\node.exe'}), /private path/i);
  // Review round 1 of #120 (nit 6): the error names kinds of finding, not the path, so it can be pasted into a log.
  assert.throws(() => buildGh51PilotPlan({...options, node: 'C:\\Users\\alice\\AppData\\Local\\mise\\node.exe'}), error => !/alice/i.test(error.message));
  assert.throws(() => buildGh51PilotPlan({...options, external: [{path: 'C:\\Users\\bob\\x.exe', sha256: 'c'.repeat(64)}]}), /private path/i);
});

// Review round 1 of #120 (nit 6): makeGh51PilotPlan reads this repository, the files and a browser through Playwright. A fake
// Playwright stands in for the browser. Where the temporary directory is a per-user directory the plan is refused, and the
// error must not name the path.
test('GH-51 AC-12: makeGh51PilotPlan records the facts it reads and masks a refused path', {timeout: 60000}, async t => {
  const repo = new URL('..', import.meta.url);
  if (execFileSync('git', ['status', '--porcelain', '--untracked-files=all'], {cwd: repo, encoding: 'utf8'}).trim()) { t.skip('the repository working tree is not clean'); return; }
  const root = await mkdtemp(join(tmpdir(), 'gh51-make-plan-'));
  try {
    await mkdir(join(root, 'playwright-core'));
    const playwright = join(root, 'playwright-core', 'index.mjs');
    await writeFile(playwright, `export const chromium = {launch: async () => ({version: () => '1.2.3', close: async () => {}})};`);
    await writeFile(join(root, 'playwright-core', 'package.json'), JSON.stringify({version: '9.9.9'}));
    const browser = join(root, 'browser.exe');
    await writeFile(browser, 'not a browser');
    const privacy = {home: join(root, 'home'), user: 'gh51-nobody'};
    const outcome = await makeGh51PilotPlan({node: process.execPath, browser, playwright, privacy}).then(bytes => ({bytes}), error => ({error}));
    if (outcome.error) {
      assert.match(outcome.error.message, /private path/i);
      assert.ok(!outcome.error.message.toLowerCase().includes(root.toLowerCase()), outcome.error.message);
      assert.ok(gh51PrivatePaths(root, privacy).length > 0, outcome.error.message);
      return;
    }
    const plan = JSON.parse(outcome.bytes.toString('utf8'));
    assert.equal(plan.fixed.source.commit, execFileSync('git', ['rev-parse', 'HEAD'], {cwd: repo, encoding: 'utf8'}).trim());
    assert.deepEqual(plan.fixed.external.map(x => x.path), [process.execPath, browser, playwright]);
    assert.deepEqual(plan.fixed.environment.browser, {status: 'observed', value: '1.2.3'});
    assert.deepEqual(plan.fixed.environment.tools, {status: 'observed', value: 'playwright-core 9.9.9'});
    assert.deepEqual(plan.fixed.environment.runtime, {status: 'observed', value: `node ${process.version}`});
  } finally { await rm(root, {recursive: true, force: true}); }
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {buildGh51PilotPlan, gh51PrivatePaths, gh51PublicFindings} from '../tools/gh51-pilot-plan.mjs';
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
  assert.throws(() => buildGh51PilotPlan({...options, external: [{path: 'C:\\Users\\bob\\x.exe', sha256: 'c'.repeat(64)}]}), /private path/i);
});

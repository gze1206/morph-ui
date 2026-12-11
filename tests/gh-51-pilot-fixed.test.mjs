import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import {mkdtemp, readFile, rm, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';
import {gh51CollectorExecutionMode, gh51HostObservation, runGh51PilotBlock} from '../tools/gh51-pilot.mjs';
import {buildGh51JobRunner} from '../tools/gh51-job-build.mjs';

const windows = process.platform === 'win32';
if (windows) {
  test.before(() => { buildGh51JobRunner(); });
}

const environmentFields = ['os', 'cpu', 'gpu', 'driver', 'sdk', 'runtime', 'executionMode', 'tfm',
  'engine', 'browser', 'renderer', 'buildMode', 'resolution', 'dpr', 'font', 'vsync',
  'frameLimit', 'backgroundLoad', 'processCache', 'engineCache', 'osFileCache',
  'tieredCompilation', 'tieredPgo', 'readyToRun', 'gcMode', 'concurrentGc',
  'powerPlan', 'cpuClock', 'turbo', 'processPriority', 'affinity', 'unityBackend',
  'profiler', 'debugger', 'counterScope', 'tools'];
// The fixed section is checked against the repository the running code comes from, not against the caller's directory.
const repo = resolve(fileURLToPath(new URL('..', import.meta.url)));
const inputPath = 'tests/fixtures/gh51-job/fixed-input.txt';
const git = (...args) => execFileSync('git', args, {cwd: repo, encoding: 'utf8'}).trim();
const sha256 = async path => createHash('sha256').update(await readFile(path)).digest('hex');

// GH-51 AC-12: a fixed plan binds the clean source commit of the running code, input and external tool hashes and the
// host environment; the block checks them before and after the groups and checks each collector's own report.
test('GH-51 AC-12: a fixed pilot plan checks the running source, inputs, tools and host', {timeout: 120000}, async t => {
  if (git('status', '--porcelain', '--untracked-files=all')) { t.skip('the repository working tree is not clean'); return; }
  const root = await mkdtemp(join(tmpdir(), 'gh51-fixed-'));
  const untracked = join(repo, 'tests', 'fixtures', 'gh51-job', `untracked-${process.pid}.txt`);
  // Restored byte for byte: a git checkout could rewrite line endings under core.autocrlf.
  const original = await readFile(join(repo, inputPath));
  try {
    const commit = git('rev-parse', 'HEAD');
    const fake = join(root, 'fake-playwright.mjs');
    const browser = join(root, 'browser.exe');
    await writeFile(browser, 'not a browser');
    const writeFake = mutate => writeFile(fake, `import {appendFileSync} from 'node:fs';
      export const chromium = {launch: async () => ({version: () => 'fake-browser 1.0', close: async () => {},
      newPage: async () => ({goto: async () => {}, focus: async () => {}, keyboard: {press: async () => {}}, evaluate: async (_, group) => {
        if (typeof group === 'string' && group.startsWith('focus:')) return {'focus:active': null, 'focus:attached': false}[group] ?? null;
        if (${JSON.stringify(mutate)} && group === 'manual-optimized') appendFileSync(${JSON.stringify(join(repo, inputPath))}, 'changed\\n');
        return {engine: 'threejs', workload: 'wrappers', stage: 'display', group, metrics: {'frame-ms': 2.5}};
      }})})};`);
    await writeFake(false);
    const runner = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
    const groups = ['pass-off', 'pass-on', 'manual-optimized'];
    const commands = Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: [runner, browser, fake, '-', group]}]));
    const host = gh51HostObservation();
    assert.deepEqual(Object.keys(host), ['os', 'cpu', 'runtime']);
    const environment = Object.fromEntries(environmentFields.map(name => [name, {status: 'unobserved', reason: 'not collected in this test'}]));
    for (const field of Object.keys(host)) environment[field] = {status: 'observed', value: host[field]};
    environment.browser = {status: 'observed', value: 'fake-browser 1.0'};
    environment.profiler = {status: 'observed', value: 'not-attached'};
    environment.debugger = {status: 'observed', value: 'not-attached'};
    environment.executionMode = {status: 'observed', value: gh51CollectorExecutionMode};
    const external = [{path: process.execPath, sha256: await sha256(process.execPath)}, {path: browser, sha256: await sha256(browser)},
      {path: fake, sha256: await sha256(fake)}];
    const fixed = {source: {commit}, inputs: [{path: inputPath, sha256: await sha256(join(repo, inputPath))}], external, environment};
    let run = 0;
    async function attempt(planFixed, {cwd = repo, ...options} = {}) {
      const plan = {kind: 'pilot', target: {engine: 'threejs', workload: 'wrappers', stage: 'display'}, groups, commands, cache: 'cold',
        metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 30000, ...(planFixed ? {fixed: planFixed} : {})};
      const bytes = Buffer.from(JSON.stringify(plan));
      const planId = createHash('sha256').update(bytes).digest('hex');
      const freeze = {planId, commit: 'a'.repeat(40), planUrl: `https://github.com/gze1206/morph-ui/blob/${'a'.repeat(40)}/docs/benchmarks/gh-51/pilot.json`,
        recordUrl: 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456', timestamp: '2026-01-01T00:00:00Z'};
      const output = join(root, `run-${++run}.jsonl`);
      const result = await runGh51PilotBlock({planBytes: bytes, freeze, start: {planId, timestamp: '2026-01-01T00:00:01Z'},
        runId: `pilot-${run}`, blockIndex: 0, cwd, output, ...options});
      return {result, evidence: JSON.parse(await readFile(output + '.processes.json', 'utf8'))};
    }

    const {result, evidence} = await attempt(fixed);
    assert.equal(result.processesComplete, true, JSON.stringify(result.samples));
    assert.deepEqual(evidence.fixed.source, {root: repo, commit, clean: true});
    assert.deepEqual(evidence.fixed.inputs, fixed.inputs);
    assert.deepEqual(evidence.fixed.external, external);
    assert.deepEqual(evidence.fixed.host, host);
    assert.deepEqual(evidence.fixed.environmentGaps, environmentFields.filter(name => !['os', 'cpu', 'runtime', 'executionMode', 'browser', 'profiler', 'debugger'].includes(name)));
    assert.deepEqual(evidence.fixed.after, {source: 'clean', inputs: 'unchanged', external: 'unchanged'});

    assert.deepEqual((await attempt(null)).evidence.fixed, {applied: false});
    await assert.rejects(attempt(null, {requireFixed: true}), /fixed/i);

    // Review round 1 (must-fix): the caller's directory must be the repository of the running code.
    await assert.rejects(attempt(fixed, {cwd: root}), /source root/i);
    await assert.rejects(attempt({...fixed, source: {commit: '0'.repeat(40)}}), /commit/i);
    await assert.rejects(attempt({...fixed, inputs: [{path: inputPath, sha256: '0'.repeat(64)}]}), /hash/i);
    await assert.rejects(attempt({...fixed, external: [...external.slice(0, 2), {path: fake, sha256: '0'.repeat(64)}]}), /external/i);
    await assert.rejects(attempt({...fixed, external: external.slice(0, 2)}), /external/i);
    // Review round 1: host values the runner reads itself cannot be avoided by recording them as unobserved.
    for (const field of ['os', 'cpu', 'runtime', 'browser']) {
      await assert.rejects(attempt({...fixed, environment: {...environment, [field]: {status: 'unobserved', reason: 'skipped'}}}), new RegExp(`environment.*${field}`, 'i'));
    }
    await assert.rejects(attempt({...fixed, environment: {...environment, os: {status: 'observed', value: 'Other OS'}}}), /environment.*os/i);
    // The registered execution mode must be the one the block enforces (no node options, NODE_* removed).
    await assert.rejects(attempt({...fixed, environment: {...environment, executionMode: {status: 'observed', value: 'inherit'}}}), /environment.*executionMode/i);
    await assert.rejects(attempt({...fixed, environment: {...environment, profiler: {status: 'observed', value: 'attached'}}}), /profiler/i);
    // A collector that reports another browser than the plan fixes is a failed sample.
    const otherBrowser = await attempt({...fixed, environment: {...environment, browser: {status: 'observed', value: 'other-browser 2.0'}}});
    assert.deepEqual(otherBrowser.result.samples.map(x => x.status), ['failed', 'failed', 'failed']);
    assert.match(otherBrowser.result.samples[0].reason, /browser/i);

    // Review round 1 (must-fix): an untracked file or a modified tracked file in the running repository is refused.
    await writeFile(untracked, 'x');
    await assert.rejects(attempt(fixed), /clean/i);
    await rm(untracked);
    await writeFile(join(repo, inputPath), 'modified\n');
    await assert.rejects(attempt(fixed), /clean/i);
    await writeFile(join(repo, inputPath), original);

    // A tracked input that changes while the groups run: the collector reports an unclean source and the block is not complete.
    await writeFake(true);
    const changed = await attempt({...fixed, external: [...external.slice(0, 2), {path: fake, sha256: await sha256(fake)}]});
    assert.deepEqual(changed.evidence.fixed.after, {source: 'dirty', inputs: 'changed', external: 'unchanged'});
    assert.equal(changed.result.samples.find(x => x.group === 'manual-optimized').status, 'failed');
    assert.match(changed.result.samples.find(x => x.group === 'manual-optimized').reason, /source/i);
    assert.equal(changed.result.processesComplete, false);
  } finally {
    await rm(untracked, {force: true});
    await writeFile(join(repo, inputPath), original);
    await rm(root, {recursive: true, force: true});
  }
});

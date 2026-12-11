import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import {mkdir, mkdtemp, readFile, rm, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {fileURLToPath} from 'node:url';
import {gh51HostObservation, runGh51PilotBlock} from '../tools/gh51-pilot.mjs';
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

// GH-51 AC-12: a fixed plan binds the clean source commit, input hashes and host environment, checked before and after the block.
test('GH-51 AC-12: a fixed pilot plan checks source, inputs and host before and after the block', {timeout: 60000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-fixed-'));
  try {
    const source = join(root, 'source');
    await mkdir(source);
    const git = (...args) => execFileSync('git', args, {cwd: source, encoding: 'utf8'}).trim();
    git('init', '-q');
    git('config', 'user.email', 'test@example.com');
    git('config', 'user.name', 'test');
    git('config', 'core.autocrlf', 'false');
    await writeFile(join(source, 'input.txt'), 'fixture\n');
    git('add', 'input.txt');
    git('commit', '-q', '-m', 'input');
    const commit = git('rev-parse', 'HEAD');
    const inputHash = createHash('sha256').update('fixture\n').digest('hex');

    const fake = join(root, 'fake-playwright.mjs');
    const writeFake = mutate => writeFile(fake, `import {appendFileSync} from 'node:fs';
      export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
      newPage: async () => ({goto: async () => {}, evaluate: async (_, group) => {
        if (${JSON.stringify(mutate)} && group === 'manual-optimized') appendFileSync(${JSON.stringify(join(source, 'input.txt'))}, 'changed\\n');
        return {engine: 'threejs', workload: 'wrappers', stage: 'display', group, metrics: {'frame-ms': 2.5}};
      }})})};`);
    await writeFake(false);
    const runner = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
    const groups = ['pass-off', 'pass-on', 'manual-optimized'];
    const commands = Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: [runner, 'unused', fake, '-', group]}]));
    const host = gh51HostObservation();
    assert.equal(typeof host.os, 'string');
    assert.equal(typeof host.cpu, 'string');
    const environment = Object.fromEntries(environmentFields.map(name => [name, {status: 'unobserved', reason: 'not collected in this test'}]));
    environment.os = {status: 'observed', value: host.os};
    environment.cpu = {status: 'observed', value: host.cpu};
    environment.profiler = {status: 'observed', value: 'not-attached'};
    environment.debugger = {status: 'observed', value: 'not-attached'};
    const fixed = {source: {commit}, inputs: [{path: 'input.txt', sha256: inputHash}], environment};
    let run = 0;
    async function attempt(planFixed, options = {}) {
      const plan = {kind: 'pilot', target: {engine: 'threejs', workload: 'wrappers', stage: 'display'}, groups, commands, cache: 'cold',
        metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 10000, ...(planFixed ? {fixed: planFixed} : {})};
      const bytes = Buffer.from(JSON.stringify(plan));
      const planId = createHash('sha256').update(bytes).digest('hex');
      const freeze = {planId, commit: 'a'.repeat(40), planUrl: `https://github.com/gze1206/morph-ui/blob/${'a'.repeat(40)}/docs/benchmarks/gh-51/pilot.json`,
        recordUrl: 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456', timestamp: '2026-01-01T00:00:00Z'};
      const output = join(root, `run-${++run}.jsonl`);
      const result = await runGh51PilotBlock({planBytes: bytes, freeze, start: {planId, timestamp: '2026-01-01T00:00:01Z'},
        runId: `pilot-${run}`, blockIndex: 0, cwd: source, output, ...options});
      return {result, evidence: JSON.parse(await readFile(output + '.processes.json', 'utf8'))};
    }

    const {result, evidence} = await attempt(fixed);
    assert.equal(result.processesComplete, true);
    assert.deepEqual(evidence.fixed.source, {commit, clean: true});
    assert.deepEqual(evidence.fixed.inputs, [{path: 'input.txt', sha256: inputHash}]);
    assert.deepEqual(evidence.fixed.host, host);
    assert.deepEqual(evidence.fixed.environmentGaps, environmentFields.filter(name => !['os', 'cpu', 'profiler', 'debugger'].includes(name)));
    assert.deepEqual(evidence.fixed.after, {source: 'clean', inputs: 'unchanged'});
    assert.equal(evidence.fixed.applied, true);

    // Without a fixed section the block says so, and a caller that requires it is refused before any group starts.
    assert.deepEqual((await attempt(null)).evidence.fixed, {applied: false});
    await assert.rejects(attempt(null, {requireFixed: true}), /fixed/i);

    await assert.rejects(attempt({...fixed, source: {commit: '0'.repeat(40)}}), /commit/i);
    await assert.rejects(attempt({...fixed, inputs: [{path: 'input.txt', sha256: '0'.repeat(64)}]}), /hash/i);
    await assert.rejects(attempt({...fixed, environment: {...environment, os: {status: 'observed', value: 'Other OS'}}}), /environment.*os/i);
    await assert.rejects(attempt({...fixed, environment: {...environment, cpu: {status: 'observed', value: 'Other CPU'}}}), /environment.*cpu/i);
    await assert.rejects(attempt({...fixed, environment: {...environment, profiler: {status: 'observed', value: 'attached'}}}), /profiler/i);
    await writeFile(join(source, 'stray.txt'), 'x');
    await assert.rejects(attempt(fixed), /clean/i);
    await rm(join(source, 'stray.txt'));

    // An input that changes while the groups run is reported, and the block is not complete.
    await writeFake(true);
    const changed = await attempt(fixed);
    assert.deepEqual(changed.evidence.fixed.after, {source: 'dirty', inputs: 'changed'});
    assert.equal(changed.result.processesComplete, false);
  } finally { await rm(root, {recursive: true, force: true}); }
});

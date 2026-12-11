import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {spawnSync} from 'node:child_process';
import {mkdtemp, readFile, rm, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {fileURLToPath, pathToFileURL} from 'node:url';
import {gh51CollectorAllowedVariables, gh51CollectorEnvironment, runGh51PilotBlock} from '../tools/gh51-pilot.mjs';
import {authenticateGh51Registration} from '../tools/gh51-registration.mjs';
import {gh51PilotIsolation, runGh51PilotTreeBlock, runGh51PilotJobBlock} from '../tools/gh51-pilot-process.mjs';
import {gh51JobRunnerPath} from '../tools/gh51-job-process.mjs';
import {buildGh51JobRunner} from '../tools/gh51-job-build.mjs';

const windows = process.platform === 'win32';
if (windows) {
  test.before(() => { buildGh51JobRunner(); });
}
const sha256 = async path => createHash('sha256').update(await readFile(path)).digest('hex');

// GH-51 AC-14 AC-15 AC-16: registered metadata, process order and excluded pilot samples stay connected.
test('pilot block runs registered groups in attempt order and preserves failures', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-pilot-'));
  try {
    const groups = ['pass-off', 'pass-on', 'manual-optimized'];
    const fake = join(root, 'fake-playwright.mjs');
    const runner = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
    const writeFake = async mode => writeFile(fake, `export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
      newPage: async () => ({goto: async () => {}, focus: async () => {}, keyboard: {press: async () => {}}, evaluate: async (_, group) => {
        if (typeof group === 'string' && group.startsWith('focus:')) return {'focus:active': null, 'focus:attached': false}[group] ?? null;
        if (${JSON.stringify(mode)} === 'normal' && group === 'pass-on') throw new Error('simulated failure');
        if (${JSON.stringify(mode)} === 'malformed' && group === 'pass-off') return 'wrong-output';
        return {engine: ${JSON.stringify(mode)} === 'mismatch' && group === 'pass-off' ? 'other' : 'threejs', workload:'wrappers', stage:'display', group,
          metrics: ${JSON.stringify(mode)} === 'malformed' && group === 'manual-optimized' ? {} : {'frame-ms':2.5}};
      }})})};`);
    await writeFake('normal');
    const commands = Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: [runner, 'unused', fake, '-', group]}]));
    const target = {engine: 'threejs', workload: 'wrappers', stage: 'display'};
    const bytes = Buffer.from(JSON.stringify({kind: 'pilot', target, groups, commands, cache: 'cold', metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 10000}));
    const planId = createHash('sha256').update(bytes).digest('hex');
    const commit = 'a'.repeat(40);
    const freeze = {planId, commit, planUrl: `https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/pilot.json`,
      recordUrl: 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456', timestamp: '2026-01-01T00:00:00Z'};
    const start = {planId, timestamp: '2026-01-01T00:00:01Z'};
    const output = join(root, 'samples.jsonl');
    const result = await runGh51PilotBlock({planBytes: bytes, freeze, start, runId: 'pilot-1', blockIndex: 1, cwd: root, output});
    assert.deepEqual(result.order, ['pass-off', 'manual-optimized', 'pass-on']);
    assert.deepEqual(result.samples.map(x => x.status), ['excluded', 'excluded', 'failed']);
    assert.deepEqual(result.samples.map(x => x.value), [2.5, 2.5, null]);
    assert.match(result.samples[0].reason, /pilot/i);
    const lines = (await readFile(output, 'utf8')).trimEnd().split('\n').map(JSON.parse);
    assert.equal(lines[0].runId, 'pilot-1');
    assert.deepEqual(lines.slice(1).map(x => x.group), result.order);
    const evidence = JSON.parse(await readFile(output + '.processes.json', 'utf8'));
    assert.equal(evidence.pilot, true);
    // GH-51 AC-14: a block run without GitHub authentication says so in its evidence.
    assert.deepEqual(evidence.registration, {authenticated: false});
    assert.equal(evidence.blockValid, false);
    assert.equal(evidence.processesComplete, false);
    assert.deepEqual(evidence.processRecords.map(x => x.status), ['ok', 'ok', 'exit-failed']);
    assert.notEqual(evidence.processRecords[2].exitCode, 0);
    // ADR 0005: on Windows every group runs in its own job and the evidence names the helper that ran it.
    if (windows) {
      assert.equal(evidence.isolation.method, 'windows-job');
      assert.equal(evidence.isolation.runnerSha256, await sha256(gh51JobRunnerPath));
      assert.equal(evidence.isolation.wrapperSha256, await sha256(fileURLToPath(new URL('../tools/gh51-job-process.mjs', import.meta.url))));
      assert.deepEqual(evidence.processRecords.map(x => [x.childInJob, x.treeCleanup]), Array(3).fill([true, 'confirmed']));
    } else {
      assert.equal(evidence.isolation.method, 'process-tree');
    }
    await assert.rejects(runGh51PilotBlock({planBytes: bytes, freeze, start, runId: 'pilot-1', blockIndex: 1, cwd: root, output}), /exist/i);
    // GH-51 AC-14: authenticated registration evidence is kept with the block, and evidence for another plan is refused.
    const responses = {
      'repos/gze1206/morph-ui/issues/comments/456': {id: 456, html_url: freeze.recordUrl, issue_url: 'https://api.github.com/repos/gze1206/morph-ui/issues/123',
        created_at: freeze.timestamp, updated_at: freeze.timestamp, user: {login: 'gze1206'}, author_association: 'OWNER', body: `계획 ID: ${planId}\n계획: ${freeze.planUrl}`},
      [`repos/gze1206/morph-ui/contents/docs/benchmarks/gh-51/pilot.json?ref=${commit}`]: {type: 'file', path: 'docs/benchmarks/gh-51/pilot.json', encoding: 'base64', content: bytes.toString('base64')},
    };
    const {evidence: registration} = await authenticateGh51Registration(bytes, freeze, start, {api: async path => structuredClone(responses[path])});
    await runGh51PilotBlock({planBytes: bytes, freeze, start, runId: 'pilot-3', blockIndex: 0, cwd: root, output: join(root, 'registered.jsonl'), registration});
    assert.deepEqual(JSON.parse(await readFile(join(root, 'registered.jsonl.processes.json'), 'utf8')).registration, {authenticated: true, ...registration});
    // Review round 1: evidence that only names the plan ID, or was changed after authentication, is refused.
    for (const forged of [{planSha256: planId, blobSha256: planId, comment: {id: 456}, raw: {}},
      {...registration, comment: {...registration.comment, author: 'someone-else'}}]) {
      await assert.rejects(runGh51PilotBlock({planBytes: bytes, freeze, start, runId: 'pilot-4', blockIndex: 0, cwd: root, output: join(root, 'other.jsonl'),
        registration: forged}), /registration/i);
    }
    await assert.rejects(runGh51PilotBlock({planBytes: bytes, freeze, start: {...start, timestamp: freeze.timestamp}, runId: 'pilot-2', blockIndex: 0, cwd: root, output: join(root, 'invalid.jsonl')}), /before/i);
    await assert.rejects(runGh51PilotBlock({planBytes: bytes, freeze, start, runId: 'formal-1', blockIndex: 0, cwd: root, output: join(root, 'formal.jsonl')}), /pilot plan/i);
    await writeFake('malformed');
    const changed = Buffer.from(JSON.stringify({kind: 'pilot', target, groups, commands, cache: 'cold', metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 10000}));
    const changedId = createHash('sha256').update(changed).digest('hex');
    const malformed = await runGh51PilotBlock({planBytes: changed, freeze: {...freeze, planId: changedId},
      start: {...start, planId: changedId}, runId: 'pilot-2', blockIndex: 0, cwd: root, output: join(root, 'malformed.jsonl')});
    assert.deepEqual(malformed.samples.map(x => x.status), ['failed', 'excluded', 'missing']);
    assert.match(malformed.samples[0].reason, /invalid pilot collector output/i);
    await writeFake('mismatch');
    const mismatchBytes = Buffer.from(JSON.stringify({kind: 'pilot', target, groups, commands, cache: 'cold', metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 10000}));
    const mismatchId = createHash('sha256').update(mismatchBytes).digest('hex');
    const mismatch = await runGh51PilotBlock({planBytes: mismatchBytes, freeze: {...freeze, planId: mismatchId},
      start: {...start, planId: mismatchId}, runId: 'pilot-3', blockIndex: 0, cwd: root, output: join(root, 'mismatch.jsonl')});
    assert.equal(mismatch.samples[0].status, 'failed');
    await writeFake('all');
    const complete = await runGh51PilotBlock({planBytes: mismatchBytes, freeze: {...freeze, planId: mismatchId},
      start: {...start, planId: mismatchId}, runId: 'pilot-all', blockIndex: 0, cwd: root, output: join(root, 'all.jsonl')});
    assert.equal(complete.processesComplete, true);
    assert.equal(complete.blockValid, false);
    commands['pass-off'].args[4] = 'pass-on';
    const wrongCommand = Buffer.from(JSON.stringify({kind: 'pilot', target, groups, commands, cache: 'cold', metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 10000}));
    const wrongId = createHash('sha256').update(wrongCommand).digest('hex');
    await assert.rejects(runGh51PilotBlock({planBytes: wrongCommand, freeze: {...freeze, planId: wrongId},
      start: {...start, planId: wrongId}, runId: 'pilot-4', blockIndex: 0, cwd: root, output: join(root, 'wrong.jsonl')}), /command/i);
    commands['pass-off'].args[4] = 'pass-off';
    const wrongTarget = Buffer.from(JSON.stringify({kind: 'pilot', target: {...target, engine: 'other'}, groups, commands, cache: 'cold', metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 10000}));
    const targetId = createHash('sha256').update(wrongTarget).digest('hex');
    await assert.rejects(runGh51PilotBlock({planBytes: wrongTarget, freeze: {...freeze, planId: targetId},
      start: {...start, planId: targetId}, runId: 'pilot-5', blockIndex: 0, cwd: root, output: join(root, 'target.jsonl')}), /pilot plan/i);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// GH-51 AC-15 AC-16: a timed-out collector must not leave a descendant running.
test('pilot timeout terminates the collector process tree before continuing', {timeout: 30000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-tree-'));
  const pidFile = join(root, 'child.pid');
  let pid;
  try {
    const groups = ['pass-off', 'pass-on', 'manual-optimized'];
    const parent = `const {spawn}=require('node:child_process'); const fs=require('node:fs'); const child=spawn(process.execPath,['-e','setInterval(()=>{},1000)'],{stdio:'ignore'}); fs.writeFileSync(${JSON.stringify(pidFile)},String(child.pid)); setInterval(()=>{},1000);`;
    const commands = Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: ['-e', group === 'pass-off' ? parent :
      `process.stdout.write(JSON.stringify({engine:'threejs',workload:'wrappers',stage:'display',group:${JSON.stringify(group)},metrics:{'frame-ms':1}}))`]}]));
    const processRecords = await runGh51PilotTreeBlock(groups, 0, commands, {cwd: root, timeoutMs: 2500, maxBytes: 1048576});
    pid = Number(await readFile(pidFile, 'utf8'));
    assert.equal(processRecords[0].status, 'timeout');
    if (processRecords[0].treeCleanup === 'confirmed') {
      assert.throws(() => process.kill(pid, 0), /ESRCH/);
      assert.deepEqual(processRecords.slice(1).map(x => x.status), ['ok', 'ok']);
    } else {
      assert.equal(processRecords[0].treeCleanup, 'unverified');
      assert.deepEqual(processRecords.slice(1).map(x => x.status), ['not-run', 'not-run']);
    }
  } finally {
    if (!pid) { try { pid = Number(await readFile(pidFile, 'utf8')); } catch {} }
    if (pid) { try { process.kill(pid, 'SIGKILL'); } catch {} }
    await rm(root, {recursive: true, force: true});
  }
});

test('GH-51 AC-15: unverified failure prevents later groups from starting', async () => {
  const fail = {file: process.execPath, args: ['-e', 'process.exit(3)']};
  const other = {file: process.execPath, args: ['-e', 'process.stdout.write("must not run")']};
  const records = await runGh51PilotTreeBlock(['a', 'b', 'c'], 0, {a: fail, b: other, c: other},
    {cwd: process.cwd(), timeoutMs: 10000, maxBytes: 1024});
  assert.deepEqual(records.map(x => x.status), ['exit-failed', 'not-run', 'not-run']);
  assert.equal(records[1].errorCode, 'prior-tree-unverified');
});

// ADR 0005: a timed-out group's job is drained before the next group starts, and a failure with confirmed cleanup does not stop the block.
test('ADR 0005: job block drains a timed-out group and keeps running after a confirmed failure', {skip: !windows, timeout: 60000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-job-block-'));
  const pidFile = join(root, 'child.pid');
  try {
    const parent = `const {spawn}=require('node:child_process'); const fs=require('node:fs'); const child=spawn(process.execPath,['-e','setInterval(()=>{},1000)'],{stdio:'ignore'}); fs.writeFileSync(${JSON.stringify(pidFile)},String(child.pid)); setInterval(()=>{},1000);`;
    const ok = {file: process.execPath, args: ['-e', 'process.stdout.write("ok")']};
    const records = await runGh51PilotJobBlock(['a', 'b', 'c'], 0, {a: {file: process.execPath, args: ['-e', parent]}, b: {file: process.execPath, args: ['-e', 'process.exit(3)']}, c: ok},
      {cwd: root, timeoutMs: 2500, maxBytes: 1024});
    assert.deepEqual(records.map(x => x.group), ['a', 'b', 'c']);
    assert.deepEqual(records.map(x => x.status), ['timeout', 'exit-failed', 'ok']);
    assert.deepEqual(records.map(x => x.treeCleanup), ['confirmed', 'confirmed', 'confirmed']);
    const pid = Number(await readFile(pidFile, 'utf8'));
    assert.throws(() => process.kill(pid, 0), /ESRCH/);
    assert.equal(Buffer.from(records[2].stdoutBase64, 'base64').toString('utf8'), 'ok');
  } finally { await rm(root, {recursive: true, force: true}); }
});

// Review round 1 (nit): every command is checked before the first group starts, so a bad later command cannot leave a half-run block.
test('ADR 0005: job block rejects an invalid later command before any group runs', {skip: !windows}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-job-validate-'));
  const marker = join(root, 'ran.txt');
  try {
    const first = {file: process.execPath, args: ['-e', `require('node:fs').writeFileSync(${JSON.stringify(marker)}, 'ran')`]};
    await assert.rejects(runGh51PilotJobBlock(['a', 'b', 'c'], 0, {a: first, b: {file: 'node.exe', args: []}, c: first},
      {cwd: root, timeoutMs: 5000, maxBytes: 1024}), /Invalid job command/);
    await assert.rejects(readFile(marker), /ENOENT/);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// Review round 1: the isolation record binds the whole helper as run, and a change during the block invalidates it.
test('ADR 0005: isolation evidence covers the helper configuration and is rechecked after the block', {skip: !windows}, async () => {
  const isolation = await gh51PilotIsolation();
  const dir = join(gh51JobRunnerPath, '..');
  assert.equal(isolation.runtimeConfigSha256, await sha256(join(dir, 'Gh51JobRunner.runtimeconfig.json')));
  assert.equal(isolation.depsSha256, await sha256(join(dir, 'Gh51JobRunner.deps.json')));
  const source = fileURLToPath(new URL('../tools/gh51-job-runner/', import.meta.url));
  assert.deepEqual(isolation.sourceSha256, {'Program.cs': await sha256(join(source, 'Program.cs')), 'Gh51JobRunner.csproj': await sha256(join(source, 'Gh51JobRunner.csproj'))});
  assert.match(isolation.dotnetHost.version, /^\d+\.\d+\.\d+/);
  assert.match(isolation.dotnetHost.path, /dotnet(\.exe)?$/i);
});

test('ADR 0005: a helper that changes during the block leaves the block incomplete', async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-isolation-after-'));
  try {
    const groups = ['pass-off', 'pass-on', 'manual-optimized'];
    const fake = join(root, 'fake-playwright.mjs');
    await writeFile(fake, `export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
      newPage: async () => ({goto: async () => {}, evaluate: async (_, group) => ({engine: 'threejs', workload: 'wrappers', stage: 'display', group, metrics: {'frame-ms': 1}})})})};`);
    const runner = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
    const commands = Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: [runner, 'unused', fake, '-', group]}]));
    const bytes = Buffer.from(JSON.stringify({kind: 'pilot', target: {engine: 'threejs', workload: 'wrappers', stage: 'display'}, groups, commands,
      cache: 'cold', metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 10000}));
    const planId = createHash('sha256').update(bytes).digest('hex');
    const freeze = {planId, commit: 'a'.repeat(40), planUrl: `https://github.com/gze1206/morph-ui/blob/${'a'.repeat(40)}/docs/benchmarks/gh-51/pilot.json`,
      recordUrl: 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456', timestamp: '2026-01-01T00:00:00Z'};
    const real = await gh51PilotIsolation();
    let calls = 0;
    const isolationProbe = async () => ({...real, probe: ++calls});
    const output = join(root, 'samples.jsonl');
    const result = await runGh51PilotBlock({planBytes: bytes, freeze, start: {planId, timestamp: '2026-01-01T00:00:01Z'}, runId: 'pilot-1', blockIndex: 0,
      cwd: root, output, isolationProbe});
    const evidence = JSON.parse(await readFile(output + '.processes.json', 'utf8'));
    assert.equal(evidence.isolation.probe, 1);
    assert.equal(evidence.isolationAfter, 'changed');
    assert.equal(result.processesComplete, false);
  } finally { await rm(root, {recursive: true, force: true}); }
});

// Review round 2 of #118 (should 1): Node options and NODE_* variables can run code from outside the repository in every
// collector. A runner whose environment sets NODE_OPTIONS or NODE_PATH is refused before any group starts, and the groups
// run with every NODE_* variable removed; the evidence names what was removed and the runner's own node options.
// Review round 1 of #120 (should 1): other variables load code too (DOTNET_STARTUP_HOOKS ran a dll inside the job helper,
// CORECLR_* attach a profiler, OPENSSL_CONF loads OpenSSL providers), so the groups get an allow-listed environment only.
test('GH-51 AC-12: NODE_OPTIONS and NODE_PATH are refused and the collectors get only allow-listed variables', {timeout: 60000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-node-env-'));
  const injectedNames = ['NODE_OPTIONS', 'NODE_PATH', 'NODE_GH51_PROBE', 'DOTNET_STARTUP_HOOKS', 'CORECLR_ENABLE_PROFILING', 'CORECLR_PROFILER_PATH', 'OPENSSL_CONF'];
  const saved = Object.fromEntries(injectedNames.map(name => [name, process.env[name]]));
  try {
    const groups = ['pass-off', 'pass-on', 'manual-optimized'];
    const fake = join(root, 'fake-playwright.mjs');
    const seen = join(root, 'seen.txt');
    const injected = join(root, 'injected.mjs');
    const injectedMarker = join(root, 'injected.txt');
    await writeFile(injected, `import {appendFileSync} from 'node:fs'; appendFileSync(${JSON.stringify(injectedMarker)}, 'ran\\n');`);
    await writeFile(fake, `import {appendFileSync} from 'node:fs';
      appendFileSync(${JSON.stringify(seen)}, JSON.stringify(Object.keys(process.env).concat(process.execArgv)) + '\\n');
      export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
      newPage: async () => ({goto: async () => {}, evaluate: async (_, group) => ({engine: 'threejs', workload: 'wrappers', stage: 'display', group, metrics: {'frame-ms': 1}})})})};`);
    const runner = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
    const commands = Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: [runner, 'unused', fake, '-', group]}]));
    const bytes = Buffer.from(JSON.stringify({kind: 'pilot', target: {engine: 'threejs', workload: 'wrappers', stage: 'display'}, groups, commands,
      cache: 'cold', metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 10000}));
    const planId = createHash('sha256').update(bytes).digest('hex');
    const freeze = {planId, commit: 'a'.repeat(40), planUrl: `https://github.com/gze1206/morph-ui/blob/${'a'.repeat(40)}/docs/benchmarks/gh-51/pilot.json`,
      recordUrl: 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456', timestamp: '2026-01-01T00:00:00Z'};
    let run = 0;
    const attempt = () => runGh51PilotBlock({planBytes: bytes, freeze, start: {planId, timestamp: '2026-01-01T00:00:01Z'}, runId: `pilot-${++run}`,
      blockIndex: 0, cwd: root, output: join(root, `samples-${run}.jsonl`)});

    // The runner's own node options are recorded (the test runner passes its own flags); the pilot CLI refuses them.
    assert.deepEqual(gh51CollectorEnvironment({Path: 'p', TEMP: 't', node_test_context: 'c', DOTNET_STARTUP_HOOKS: 'h'}, ['--require=x']),
      {env: {Path: 'p', TEMP: 't'}, record: {execArgv: ['--require=x'], passed: ['Path', 'TEMP'], removed: ['DOTNET_STARTUP_HOOKS', 'node_test_context']}});
    const cli = spawnSync(process.execPath, ['--no-warnings', fileURLToPath(new URL('../tools/run-gh51-pilot.mjs', import.meta.url))], {encoding: 'utf8'});
    assert.notEqual(cli.status, 0);
    assert.match(cli.stderr, /node options/i);
    process.env.NODE_OPTIONS = `--import=${pathToFileURL(injected).href}`;
    await assert.rejects(attempt(), /NODE_OPTIONS/);
    delete process.env.NODE_OPTIONS;
    process.env.NODE_PATH = root;
    await assert.rejects(attempt(), /NODE_PATH/);
    delete process.env.NODE_PATH;
    await assert.rejects(readFile(seen), {code: 'ENOENT'});
    await assert.rejects(readFile(injectedMarker), {code: 'ENOENT'});

    process.env.NODE_GH51_PROBE = '1';
    // A startup hook that does not exist stops any .NET process it reaches, so the job helper would fail if it were passed on.
    process.env.DOTNET_STARTUP_HOOKS = join(root, 'missing-hook.dll');
    process.env.CORECLR_ENABLE_PROFILING = '1';
    process.env.CORECLR_PROFILER_PATH = join(root, 'missing-profiler.dll');
    process.env.OPENSSL_CONF = join(root, 'missing-openssl.cnf');
    const result = await attempt();
    assert.equal(result.processesComplete, true, JSON.stringify(result.samples));
    const allowed = new Set(gh51CollectorAllowedVariables.map(name => name.toLowerCase()));
    assert.deepEqual((await readFile(seen, 'utf8')).trimEnd().split('\n').map(JSON.parse).map(names => names.filter(name => !allowed.has(name.toLowerCase()))), [[], [], []]);
    const evidence = JSON.parse(await readFile(join(root, `samples-${run}.jsonl.processes.json`), 'utf8'));
    assert.deepEqual(evidence.node.execArgv, process.execArgv);
    for (const name of ['NODE_GH51_PROBE', 'DOTNET_STARTUP_HOOKS', 'CORECLR_ENABLE_PROFILING', 'CORECLR_PROFILER_PATH', 'OPENSSL_CONF']) {
      assert.ok(evidence.node.removed.includes(name), JSON.stringify(evidence.node));
    }
    assert.ok(evidence.node.passed.every(name => allowed.has(name.toLowerCase())));
    assert.deepEqual(evidence.publicCheck, {applied: false});
  } finally {
    for (const [key, value] of Object.entries(saved)) { if (value === undefined) delete process.env[key]; else process.env[key] = value; }
    await rm(root, {recursive: true, force: true});
  }
});

// Review round 1 of #120 (should 2): with publicCheck the block refuses to write evidence that names a private path, here a
// home directory in UTF-16LE collector output, and its error names only the kinds of finding.
test('GH-51 AC-12: a block with publicCheck writes nothing when its evidence names a private path', {timeout: 60000}, async () => {
  const root = await mkdtemp(join(tmpdir(), 'gh51-public-check-'));
  try {
    const groups = ['pass-off', 'pass-on', 'manual-optimized'];
    const fake = join(root, 'fake-playwright.mjs');
    await writeFile(fake, `process.stderr.write(Buffer.from('warning in C:\\\\Users\\\\alice\\\\profile', 'utf16le'));
      export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
      newPage: async () => ({goto: async () => {}, evaluate: async (_, group) => ({engine: 'threejs', workload: 'wrappers', stage: 'display', group, metrics: {'frame-ms': 1}})})})};`);
    const runner = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
    const commands = Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: [runner, 'unused', fake, '-', group]}]));
    const bytes = Buffer.from(JSON.stringify({kind: 'pilot', target: {engine: 'threejs', workload: 'wrappers', stage: 'display'}, groups, commands,
      cache: 'cold', metrics: [{name: 'frame-ms', unit: 'ms'}], timeoutMs: 10000}));
    const planId = createHash('sha256').update(bytes).digest('hex');
    const freeze = {planId, commit: 'a'.repeat(40), planUrl: `https://github.com/gze1206/morph-ui/blob/${'a'.repeat(40)}/docs/benchmarks/gh-51/pilot.json`,
      recordUrl: 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456', timestamp: '2026-01-01T00:00:00Z'};
    const output = join(root, 'samples.jsonl');
    const error = await runGh51PilotBlock({planBytes: bytes, freeze, start: {planId, timestamp: '2026-01-01T00:00:01Z'}, runId: 'pilot-1',
      blockIndex: 0, cwd: root, output, publicCheck: true, privacy: {home: 'C:\\Users\\alice', user: 'alice'}}).then(() => null, x => x);
    assert.ok(error, 'the block must refuse to write');
    assert.match(error.message, /private path/i);
    assert.doesNotMatch(error.message, /alice/i);
    await assert.rejects(readFile(output), {code: 'ENOENT'});
    await assert.rejects(readFile(output + '.processes.json'), {code: 'ENOENT'});
  } finally { await rm(root, {recursive: true, force: true}); }
});

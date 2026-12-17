import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {mkdtemp, readdir, readFile, rm, writeFile} from 'node:fs/promises';
import {existsSync} from 'node:fs';
import {homedir, tmpdir} from 'node:os';
import {join} from 'node:path';
import {fileURLToPath} from 'node:url';
import {spawnSync} from 'node:child_process';
import {classifyGh51FormalAttempt, gh51FormalValidityRule, runGh51FormalRun, verifyGh51FormalPlan} from '../tools/gh51-formal.mjs';
import {passingWrapperRecord} from './gh-51-wrapper-record.mjs';
import {gh51BlockOrder, gh51PairedSummary, readGh51RawSamples} from '../tools/phase2-benchmark.mjs';
import {buildGh51JobRunner} from '../tools/gh51-job-build.mjs';

const groups = ['pass-off', 'pass-on', 'manual-optimized'];
const runner = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
// GH-51 AC-3 AC-11: every comparison states its side cost: a cap on a MorphUI candidate's input read and parse, or not
// applicable for the manual group, which reads no input.
const sideCost = {metric: 'read-parse-ms', unit: 'ms', group: 'pass-on', statistic: 'p50', cap: 16.7, cache: 'cold', method: 'one 60 Hz frame; policy value, not set from data'};
const noInput = {status: 'not-applicable', reason: 'the manual group reads no input'};
const comparison = candidate => ({kind: 'pass', baseline: 'pass-off', candidate,
  sideCost: candidate === 'manual-optimized' ? noInput : {...sideCost, group: candidate},
  primary: {metric: 'frame-ms', unit: 'ms', direction: 'lower-is-better', denominator: 'none', thresholdUnit: 'ms', workload: 'wrappers',
    noise: {value: 0.5, unit: 'ms', method: 'test value'}, minimumGain: 1, maxRegression: 1},
  guardrails: [{metric: 'prepare-ms', unit: 'ms', direction: 'lower-is-better', denominator: 'none', thresholdUnit: 'ms',
    noise: {value: 0.5, unit: 'ms', method: 'test value'}, maxRegression: 1, statistic: 'p50'}]});

function formalPlan(fake, overrides = {}) {
  const series = overrides.series ?? [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 4}, {cache: 'warm', warmup: 2, validTarget: 1, maxAttempts: 2}];
  return {kind: 'formal', target: {engine: 'threejs', workload: 'wrappers', stage: 'display'}, groups,
    commands: Object.fromEntries(groups.map(group => [group, {file: process.execPath, args: [runner, 'unused', fake, '-', group]}])),
    metrics: [{name: 'frame-ms', unit: 'ms', direction: 'lower-is-better'}, {name: 'prepare-ms', unit: 'ms', direction: 'lower-is-better'}],
    timeoutMs: 10000,
    series,
    validity: gh51FormalValidityRule,
    runs: {count: 2, minIntervalMinutes: 30, ids: ['formal-1', 'formal-2']},
    comparisons: [comparison('pass-on'), comparison('manual-optimized')],
    rationale: {pilot: [{ref: 'docs/benchmarks/gh-51/pilot-2026-12-11.json', sha256: 'd'.repeat(64)}], warmup: 'test warm-up rationale',
      p95: 'test p95 sample size rationale'},
    decision: {target: {tfm: 'browser-esm', hostRuntime: 'Edge'}, affectedTargets: [{tfm: 'browser-esm', hostRuntime: 'Edge'}],
      series: Array.isArray(series) && series.length ? [...new Set(series.map(x => x?.cache))] : ['cold']},
    conformance: {status: 'unverified', evidence: []},
    ...overrides};
}

// The fake browser counts collector processes in a shared file so a test can fail a chosen process. Each call of evaluate
// is logged with the group, so warm-ups are visible.
async function writeFake(root, control) {
  const fake = join(root, 'fake-playwright.mjs');
  const counter = join(root, 'counter.txt');
  const calls = join(root, 'calls.txt');
  await writeFile(join(root, 'control.json'), JSON.stringify(control));
  await writeFile(fake, `import {appendFileSync, existsSync, readFileSync, writeFileSync} from 'node:fs';
    const control = JSON.parse(readFileSync(${JSON.stringify(join(root, 'control.json'))}, 'utf8'));
    const process_ = existsSync(${JSON.stringify(counter)}) ? Number(readFileSync(${JSON.stringify(counter)}, 'utf8')) : 0;
    writeFileSync(${JSON.stringify(counter)}, String(process_ + 1));
    export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
      newPage: async () => ({goto: async () => {}, focus: async () => {}, keyboard: {press: async () => {}}, evaluate: async (_, group) => {
        if (typeof group === 'string' && group.startsWith('focus:')) return {'focus:active': null, 'focus:attached': false}[group] ?? null;
        appendFileSync(${JSON.stringify(calls)}, process_ + ' ' + group + '\\n');
        if ((control.fail ?? []).includes(process_)) throw new Error('simulated failure');
        return {engine: 'threejs', workload: 'wrappers', stage: 'display', group, replayPass: true, hasPixels: true,
          frameSha256: (control.otherFrame ?? []).includes(process_) ? 'b'.repeat(64) : 'a'.repeat(64),
          metrics: {'frame-ms': 2 + process_, 'prepare-ms': 1}};
      }})})};`);
  return {fake, calls};
}

function registration(plan) {
  const bytes = Buffer.from(JSON.stringify(plan));
  const planId = createHash('sha256').update(bytes).digest('hex');
  const freeze = {planId, commit: 'a'.repeat(40), planUrl: `https://github.com/gze1206/morph-ui/blob/${'a'.repeat(40)}/docs/benchmarks/gh-51/formal.json`,
    recordUrl: 'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456', timestamp: '2026-01-01T00:00:00Z'};
  return {bytes, planId, freeze};
}

// A block runner that starts no process: each attempt's records come from `control(attempt, group)`, which returns
// changes to a record that ended `ok` with a valid collector output. `data` changes the collector output.
const fixedSection = {source: {commit: 'c'.repeat(40)}, inputs: [], external: [], environment: {browser: {status: 'observed', value: 'fake'}}};
function fakeBlock(control = () => ({}), calls = []) {
  return async (blockGroups, attempt, commands, options) => {
    calls.push({attempt, commands, options});
    return gh51BlockOrder(blockGroups, attempt).map(group => {
      const {data: dataChange = {}, ...recordChange} = control(attempt, group) ?? {};
      const data = {browser: 'fake', engine: 'threejs', workload: 'wrappers', stage: 'display', group, replayPass: true, hasPixels: true,
        frameSha256: 'a'.repeat(64), metrics: {'frame-ms': 2, 'prepare-ms': 1}, warmup: Number(commands[group].args.at(-1)),
        sourceCommit: 'c'.repeat(40), sourceClean: true, measurementReady: false, unverified: ['focus'], ...dataChange};
      return {group, status: 'ok', exitCode: 0, stdoutBase64: Buffer.from(JSON.stringify(data)).toString('base64'), stderrBase64: '',
        treeCleanup: 'confirmed', ...recordChange};
    });
  };
}
const jobIsolation = async () => ({method: 'windows-job', runnerSha256: 'e'.repeat(64)});
let clock = 0;
const now = () => new Date(Date.parse('2026-01-02T00:00:00.000Z') + 1000 * clock++).toISOString();
async function fakeRun(root, {plan: planOverrides = {}, control, isolationProbe = jobIsolation, fixedProbe, calls, outputDir, ...options} = {}) {
  const plan = formalPlan(join(root, 'unused.mjs'), {series: [{cache: 'cold', warmup: 0, validTarget: 2, maxAttempts: 3}], ...planOverrides});
  const {bytes, planId, freeze} = registration(plan);
  const output = outputDir ?? join(root, 'run');
  const result = await runGh51FormalRun({planBytes: bytes, freeze, runId: 'formal-1', cwd: root, outputDir: output, isolationProbe,
    blockRunner: fakeBlock(control, calls), fixedProbe, now, ...options});
  const evidence = async name => JSON.parse(await readFile(join(output, `${name}.jsonl.processes.json`), 'utf8'));
  const samples = async name => {
    const path = join(output, `${name}.jsonl`);
    return (await readGh51RawSamples(path, {sha256: createHash('sha256').update(await readFile(path)).digest('hex'), planId, runId: 'formal-1'})).samples;
  };
  return {result, output, evidence, samples, plan, bytes, freeze};
}
const statuses = result => result.series.map(x => [x.cache, x.status, x.attempts, x.valid]);


export { fakeRun, formalPlan, registration, fixedSection, statuses };

import {createHash} from 'node:crypto';
import {spawnSync} from 'node:child_process';
import {existsSync, mkdtempSync, readFileSync, readdirSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {performance} from 'node:perf_hooks';
import {fileURLToPath} from 'node:url';
import {verifyEvidence, verifySource} from './phase2-benchmark.mjs';

const [planPath, freezePath, output] = process.argv.slice(2);
if (!planPath || !freezePath || !output || existsSync(output)) {
  throw new Error('Usage: node tools/run-phase2-benchmark.mjs <plan.json> <freeze.json> <new run.json>');
}
const root = fileURLToPath(new URL('../', import.meta.url));
const planBytes = readFileSync(planPath);
const freeze = JSON.parse(readFileSync(freezePath));
const run = {timestamp: new Date().toISOString(), planId: createHash('sha256').update(planBytes).digest('hex'),
  workloads: {}, environment: {}, preparation: {}, missing: {}};
const plan = verifyEvidence(planBytes, freeze, run);
verifySource(root, plan.sourceCommit);
for (const [file, expected] of Object.entries(plan.inputSha256)) {
  const bytes = readFileSync(join(root, file));
  if (createHash('sha256').update(bytes).digest('hex') !== expected) throw new Error(`Input changed: ${file}`);
}
const repetitions = String(plan.repetitions);
const scratch = mkdtempSync(join(tmpdir(), 'morph-gh27-'));
console.log(`Benchmark ${run.planId} started at ${run.timestamp}; process logs: ${scratch}`);

function execute(label, command, args, env) {
  const start = performance.now();
  const result = spawnSync(command, args, {cwd: root, env, encoding: 'utf8', timeout: 300_000,
    maxBuffer: 32 * 1024 * 1024, windowsHide: true});
  const elapsedMs = performance.now() - start;
  writeFileSync(join(scratch, `${label}.log`), (result.stdout ?? '') + (result.stderr ?? ''));
  if (result.status !== 0) {
    run.missing[label] = result.error?.code ?? `exit ${result.status}`;
    writeFileSync(join(scratch, `${label}.log`), `\n${result.error?.message ?? run.missing[label]}\n`, {flag: 'a'});
    return null;
  }
  return {stdout: result.stdout, elapsedMs};
}

function jsonLine(result, prefix) {
  const line = result?.stdout.split(/\r?\n/).find(row => row.startsWith(prefix));
  return line ? JSON.parse(line.slice(prefix.length)) : null;
}

function addRuntime({workloads, environment}, engine) {
  Object.assign(run.workloads, workloads);
  run.environment[engine] = environment;
}

const godot = process.env.GODOT_BIN;
if (godot) {
  const assets = join(root, 'games/assets');
  const fixtures = join(root, 'tests/fixtures');
  const atlas = join(scratch, 'atlas');
  const base = ['--path', 'runtimes/godot'];
  const graphic = ['--disable-vsync', '--max-fps', '0', '--audio-driver', 'Dummy', ...base];
  const prepare = (label, script, args, files) => {
    const result = execute(label, godot, ['--headless', ...base, '--script', `res://${script}`, '--', ...args]);
    if (!result) return false;
    const artifacts = Object.fromEntries(files().map(file => {
      const bytes = readFileSync(join(scratch, file));
      return [file, {bytes: bytes.length, sha256: createHash('sha256').update(bytes).digest('hex')}];
    }));
    run.preparation[label] = {elapsedMs: result.elapsedMs, includesProcessStart: true, artifacts};
    return true;
  };
  const atlasReady = prepare('godot-pack-atlas', 'atlas/pack_inventory.gd', [assets, atlas],
    () => readdirSync(atlas).sort().map(file => `atlas/${file}`));
  const binariesReady = ['24-6', '100-10'].map(layout => {
    const name = `inventory-${layout.split('-')[0]}.muil`;
    return prepare(`godot-emit-${layout}`, 'binary/emit_uil.gd',
      [assets, join(fixtures, `inventory/${layout}.json`), join(scratch, name)], () => [name]);
  }).every(Boolean);
  if (atlasReady && binariesReady) {
    const log = execute('godot-common', godot, ['--resolution', '1280x720', ...graphic, '--script',
      'res://benchmark_phase2.gd', '--', fixtures, assets, atlas, scratch, repetitions]);
    const report = jsonLine(log, 'MORPH_BENCHMARK ');
    if (report) addRuntime(report, 'godot');
    else run.missing['godot-common'] ??= 'no benchmark record';
  }
  const legacy = execute('godot-legacy', godot, ['--resolution', '640x320', ...graphic, '--script',
    'res://binary/benchmark_inventory.gd', '--', assets, join(scratch, 'legacy'), repetitions]);
  const comparison = legacy?.stdout.split(/\r?\n/).find(row => row.startsWith('{'));
  if (comparison) run.godotLegacy = JSON.parse(comparison);
  else run.missing['godot-legacy'] ??= 'no benchmark record';
} else run.missing.godot = 'GODOT_BIN is unset';

const {CHROME_PATH, PLAYWRIGHT_MODULE, UNITY_EDITOR} = process.env;
if (CHROME_PATH && PLAYWRIGHT_MODULE) {
  const path = join(scratch, 'three.json');
  if (execute('three', process.execPath, ['runtimes/threejs/benchmark-browser.mjs',
    CHROME_PATH, PLAYWRIGHT_MODULE, path, repetitions])) addRuntime(JSON.parse(readFileSync(path)), 'three');
} else run.missing.three = 'CHROME_PATH or PLAYWRIGHT_MODULE is unset';

if (UNITY_EDITOR) {
  const path = join(scratch, 'unity.json');
  const editor = execute('unity', process.execPath, ['runtimes/unity/verify.mjs', '--benchmark'],
    {...process.env, MORPH_BENCH_UNITY_OUTPUT: path, MORPH_BENCH_REPETITIONS: repetitions});
  if (editor && existsSync(path)) run.editor = JSON.parse(readFileSync(path));
  else run.missing.unity ??= 'no editor benchmark record';
} else run.missing.unity = 'UNITY_EDITOR is unset';

writeFileSync(output, JSON.stringify(run) + '\n', {flag: 'wx'});

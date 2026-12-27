import { spawnSync } from 'node:child_process';
import { checkVersions } from './check-tool-versions.mjs';
import { cpSync, mkdtempSync, readFileSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { basename, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../', import.meta.url));
const sdk = JSON.parse(readFileSync(new URL('../global.json', import.meta.url), 'utf8')).sdk.version;
const [nodeMajor, nodeMinor] = process.versions.node.split('.').map(Number);
const args = process.argv.slice(2);
if (args.length > 1 || (args.length === 1 && args[0] !== '--skip-godot')) {
  console.error('Usage: node tools/verify.mjs [--skip-godot]');
  process.exit(1);
}
if (nodeMajor < 22 || (nodeMajor === 22 && nodeMinor < 14)) {
  console.error(`Node.js 22.14.0 or later is required (found ${process.versions.node}).`);
  process.exit(1);
}

const results = [];
function record(name, status, detail = '') {
  results.push({ name, status, detail });
  return status === 'PASS';
}

function run(name, command, args, timeout) {
  console.log(`\n== ${name} ==`);
  const result = spawnSync(command, args, { cwd: root, stdio: 'inherit', timeout });
  if (result.status === 0) return record(name, 'PASS');
  const detail = result.error?.message || (result.signal ? `signal ${result.signal}` : `exit ${result.status}`);
  return record(name, 'FAIL', detail);
}

function version(command) {
  return spawnSync(command, ['--version'], { cwd: root, encoding: 'utf8', timeout: 10000 });
}

function testFiles(directory, suffix) {
  return readdirSync(new URL(`../${directory}/`, import.meta.url))
    .filter(name => name.endsWith(suffix))
    .sort();
}

const versionErrors = checkVersions(readFileSync(new URL('../mise.toml', import.meta.url), 'utf8'), readFileSync(new URL('../global.json', import.meta.url), 'utf8'), readFileSync(new URL('../.github/workflows/verify.yml', import.meta.url), 'utf8'));
record('Tool versions', versionErrors.length ? 'FAIL' : 'PASS', versionErrors.join('; '));
run('Toolchain tests', process.execPath, ['--test', 'tests/gh-42-toolchain.test.mjs', 'tests/gh-42-docs.test.mjs']);

const dotnet = version('dotnet');
const hasSdk = dotnet.status === 0 && dotnet.stdout.trim() === sdk;
const sdkRequired = `.NET SDK ${sdk} is required`;
if (!hasSdk) {
  const reason = dotnet.error?.message || dotnet.stderr?.trim() || dotnet.stdout?.trim();
  record('.NET SDK', 'FAIL', reason ? `${sdkRequired}\n    ${reason}` : sdkRequired);
}

for (const project of ['Morph.Core.Tests', 'Morph.Emit.Uxml.Tests', 'Morph.Backend.Standard.Tests']) {
  if (hasSdk) run(project, 'dotnet', ['test', `tests/${project}`, '--disable-build-servers']);
  else record(project, 'SKIP', sdkRequired);
}

if (hasSdk) {
  run('Measurement host publish, file attempt store, file barrier ledger, file root registry, file anchor copy, observer directory, observer replay, observer gate, key trust, observer signer, anchor audit, signer transport, host transport, Windows Job boundary, fixed input checks, lock, host qualification, experiment guards, barrier, anchor, anchor record, anchor authentication, authenticated anchor request, anchor service, anchor crash guards, first-state, bootstrap, initial-chain, auto-init, root-registry, recovery, guard-removal release, operator-abort, collection-adapter, protected anchor boundary, formal command, formal run record, formal plan config, formal trial, formal-attempt, formal-run, formal-publication and platform tests', 'dotnet', ['test', 'tests/MeasurementHost.Tests', '--disable-build-servers']);
  run('Measurement host equivalence', process.execPath, ['--test', 'tests/measurement-host-equivalence.test.mjs', 'tests/measurement-host-inventory.test.mjs'], 180000);
  run('Measurement host JSONL', process.execPath, ['--test', 'tests/measurement-host-jsonl.test.mjs'], 180000);
  run('Measurement host evidence', process.execPath, ['--test', '--test-concurrency=4', 'tests/measurement-host-evidence.test.mjs', 'tests/measurement-host-warm.test.mjs', 'tests/measurement-host-warm-statistics.test.mjs', 'tests/measurement-host-warm-settle.test.mjs', 'tests/measurement-host-warm-report.test.mjs', 'tests/measurement-host-paired.test.mjs', 'tests/measurement-host-formal-progress.test.mjs', 'tests/measurement-host-formal-runner.test.mjs', 'tests/measurement-host-formal-runner-differential.test.mjs', 'tests/measurement-host-formal-evidence.test.mjs', 'tests/measurement-host-formal-publication-differential.test.mjs', 'tests/measurement-host-formal-series.test.mjs', 'tests/measurement-host-formal-report.test.mjs', 'tests/measurement-host-pilot-report.test.mjs', 'tests/measurement-host-offline-plan.test.mjs', 'tests/measurement-host-consumers.test.mjs', 'tests/measurement-host-warm-format.test.mjs', 'tests/measurement-host-warm-rules.test.mjs', 'tests/measurement-host-warm-assembly.test.mjs', 'tests/measurement-host-block-evidence.test.mjs', 'tests/measurement-host-evidence-file.test.mjs', 'tests/measurement-host-evidence-pair.test.mjs', 'tests/measurement-host-warm-consumer.test.mjs', 'tests/measurement-host-formal-consumer.test.mjs', 'tests/gh-190-formal-matrix.test.mjs', 'tests/gh-190-collector-fixed.test.mjs', 'tests/gh-190-collector-reasons.test.mjs', 'tests/gh-190-frame-reasons.test.mjs', 'tests/gh-190-environment-state.test.mjs', 'tests/gh-190-attempt-validity.test.mjs', 'tests/gh-190-attempt-samples.test.mjs', 'tests/gh-190-attempt-collectors.test.mjs', 'tests/gh-190-wrapper-provenance.test.mjs', 'tests/gh-190-wrapper-input-cost.test.mjs', 'tests/gh-190-wrapper-observations.test.mjs', 'tests/gh-190-wrapper-applicability.test.mjs', 'tests/gh-190-wrapper-identity.test.mjs', 'tests/gh-190-wrapper-verdict.test.mjs', 'tests/gh-190-process-state.test.mjs', 'tests/gh-190-collector-decode.test.mjs', 'tests/measurement-host-js-keys.test.mjs', 'tests/gh-194-surrogate-matrix.test.mjs', 'tests/gh-194-provenance-keys.test.mjs', 'tests/gh-174-warm-source.test.mjs', 'tests/gh-174-warm-files.test.mjs', 'tests/gh-174-public-check.test.mjs', 'tests/gh-164-public-files.test.mjs', 'tests/gh-174-warm-cli.test.mjs', 'tests/gh-174-warm-approval.test.mjs', 'tests/gh-194-runner-hash.test.mjs', 'tests/measurement-host-lookup-scale.test.mjs', 'tests/measurement-host-lookup-working-set.test.mjs'], 480000);
  run('F# pilot plan schema and registration', process.execPath, ['--test', 'tests/gh-164-fsharp-pilot-schema.test.mjs', 'tests/gh-164-fsharp-formal-schema.test.mjs', 'tests/gh-164-fsharp-registration.test.mjs', 'tests/gh-164-fsharp-plan-create.test.mjs', 'tests/gh-164-pilot-generation-differential.test.mjs', 'tests/gh-164-fsharp-pilot-run.test.mjs'], 180000);
  run('Measurement host approval fixture independence', process.execPath, ['--test', 'tests/gh-164-fixture-independence.test.mjs'], 180000);
  run('Measurement host offline JS reference', process.execPath, ['--test', 'tests/gh-164-offline-reference.test.mjs'], 240000);
  run('Measurement host historical source', process.execPath, ['--test', 'tests/gh-164-historical-source.test.mjs'], 180000);
} else {
  record('Measurement host publish, file attempt store, file barrier ledger, file root registry, file anchor copy, observer directory, observer replay, observer gate, key trust, observer signer, anchor audit, signer transport, host transport, Windows Job boundary, fixed input checks, lock, host qualification, experiment guards, barrier, anchor, anchor record, anchor authentication, authenticated anchor request, anchor service, anchor crash guards, first-state, bootstrap, initial-chain, auto-init, root-registry, recovery, guard-removal release, operator-abort, collection-adapter, formal-attempt, formal-run, formal-publication and platform tests', 'SKIP', sdkRequired);
  record('Measurement host approval fixture independence', 'SKIP', sdkRequired);
  record('Measurement host offline JS reference', 'SKIP', sdkRequired);
  record('Measurement host historical source', 'SKIP', sdkRequired);
  record('Measurement host equivalence', 'SKIP', sdkRequired);
  record('Measurement host JSONL', 'SKIP', sdkRequired);
  record('Measurement host evidence', 'SKIP', sdkRequired);
}

run('Three.js loader', process.execPath, ['--test', 'runtimes/threejs/uil-loader.test.js', 'runtimes/threejs/binding-analysis.test.js', 'runtimes/threejs/background-sharing.test.js', 'runtimes/threejs/browser-validation.test.mjs', 'runtimes/threejs/gh51-collector.test.js', 'runtimes/threejs/gh51-asset-tracker.test.js', 'runtimes/threejs/gh51-asset-scope.test.js', 'runtimes/threejs/gh51-runner-support.test.mjs', 'runtimes/threejs/gh51-wrapper-compare.test.js', 'runtimes/threejs/gh51-hud-compare.test.js', 'runtimes/threejs/gh51-wrapper-logical.test.js']);
run('Three.js RPG', process.execPath, ['--test', 'games/idle-rpg-three/inventory.test.mjs', 'games/idle-rpg-three/logic.test.mjs']);
run('Canvas backend prototype', process.execPath, ['--test', 'runtimes/canvas/backend.test.mjs', 'runtimes/canvas/diagnostics.test.mjs', 'runtimes/canvas/text-contract.test.mjs']);
run('Canvas resource ownership', process.execPath, ['--test', 'runtimes/canvas/resources.test.mjs', 'runtimes/canvas/resource-contract.test.mjs']);
run('Phaser backend prototype', process.execPath, ['--test', 'runtimes/phaser/backend.test.mjs']);
if (hasSdk) run('Cross-target UIL', process.execPath, ['--test', 'tests/gh-42-output.test.mjs']);
else record('Cross-target UIL', 'SKIP', sdkRequired);
if (hasSdk) run('Compiler probe', process.execPath, ['--test', 'tests/gh-51-compiler-probe.test.mjs'], 180000);
else record('Compiler probe', 'SKIP', sdkRequired);
if (hasSdk) run('GH-51 job runner', process.execPath, ['--test', 'tests/gh-51-job-runner.test.mjs'], 180000);
else record('GH-51 job runner', 'SKIP', sdkRequired);
if (hasSdk) run('Cross-target backend', process.execPath, ['--test', 'tests/gh-46-cross-target.test.mjs']);
else record('Cross-target backend', 'SKIP', sdkRequired);
if (hasSdk) run('Cross-target backend services', process.execPath, ['--test', 'tests/gh-46-services-cross-target.test.mjs']);
else record('Cross-target backend services', 'SKIP', sdkRequired);
if (hasSdk) run('External backend package consumers', process.execPath, ['--test', 'tests/gh-46-external-consumers.test.mjs'], 300000);
else record('External backend package consumers', 'SKIP', sdkRequired);
if (hasSdk) run('Compiler pass surface preparation', process.execPath, ['--test', 'tests/gh-46-pass-surface.test.mjs'], 720000);
else record('Compiler pass surface preparation', 'SKIP', sdkRequired);
if (hasSdk) run('Three.js backend baseline', process.execPath, ['--test', 'tests/gh-46-engine-baseline.test.mjs']);
else record('Three.js backend baseline', 'SKIP', sdkRequired);

if (hasSdk) {
  const playgroundTests = testFiles('playground', '.test.js').map(name => `playground/${name}`);
  run('Playground', process.execPath, ['--test', ...playgroundTests]);
} else {
  record('Playground', 'SKIP', `${sdkRequired} for test rendering`);
}
run('Assets', process.execPath, ['--test', 'tools/assets/test.cjs']);
run('Public DSL', process.execPath, ['--test', 'public-dsl/compiler.test.mjs']);
run('Phase 2 fixture contracts', process.execPath, ['--test', 'tests/phase2-conformance.test.mjs']);
run('Phase 2 benchmark evidence', process.execPath, ['--test', 'tests/phase2-benchmark.test.mjs', 'tests/gh-28-benchmark.test.mjs', 'tests/gh-28-public-build.test.mjs', 'tests/gh-51-registration.test.mjs', 'tests/gh-51-registration-auth.test.mjs', 'tests/gh-51-block-schedule.test.mjs', 'tests/gh-51-environment.test.mjs', 'tests/gh-51-clean-source.test.mjs', 'tests/gh-51-input-hashes.test.mjs', 'tests/gh-51-artifact-sizes.test.mjs', 'tests/gh-51-probe-runner.test.mjs', 'tests/gh-51-raw-samples.test.mjs', 'tests/gh-51-paired-summary.test.mjs', 'tests/gh-51-threshold-plan.test.mjs', 'tests/gh-51-read-raw.test.mjs', 'tests/gh-51-candidate-decision.test.mjs', 'tests/gh-51-side-cost-decision.test.mjs', 'tests/gh-51-run-summary.test.mjs', 'tests/gh-51-formal-summary.test.mjs', 'tests/gh-51-pilot-plan.test.mjs'], 180000);
// The pilot block runs groups through the Windows job helper, which needs the SDK to build (ADR 0005).
// The fixed pilot test checks this repository's own clean source and skips when the working tree is dirty; say so here.
if (spawnSync('git', ['status', '--porcelain', '--untracked-files=all'], { cwd: root, encoding: 'utf8' }).stdout?.trim()) {
  record('GH-51 fixed pilot source check', 'SKIP', 'working tree is not clean; tests/gh-51-pilot-fixed.test.mjs skips its checks');
}
if (hasSdk || process.platform !== 'win32') run('GH-51 pilot block', process.execPath, ['--test', 'tests/gh-51-job-build.test.mjs', 'tests/gh-51-pilot-block.test.mjs', 'tests/gh-51-pilot-fixed.test.mjs', 'tests/gh-51-formal.test.mjs', 'tests/gh-51-warm-pilot.test.mjs'], 300000);
else record('GH-51 pilot block', 'SKIP', `${sdkRequired} for the Windows job helper`);

function verifyGodot() {
  if (args.includes('--skip-godot')) return record('Godot', 'SKIP', '--skip-godot was specified');

  const godot = process.env.GODOT_BIN || 'godot';
  const result = version(godot);
  if (result.error?.code === 'ENOENT') {
    return record('Godot', 'SKIP', 'Godot 4.5.1 stable was not found. Set GODOT_BIN or add godot to PATH.');
  }
  if (result.status !== 0) {
    return record('Godot version', 'FAIL', result.error?.message || result.stderr?.trim() || `exit ${result.status}`);
  }
  const found = result.stdout.trim();
  if (!/^4\.5\.1\.stable(?:\.|$)/.test(found)) {
    return record('Godot', 'SKIP', `Godot 4.5.1 stable is required (found ${found}).`);
  }

  const sandbox = mkdtempSync(join(tmpdir(), 'morph-godot-'));
  try {
    const projectPath = join(sandbox, 'runtimes/godot');
    cpSync(join(root, 'runtimes/godot'), projectPath, {
      recursive: true,
      filter: path => basename(path) !== '.godot',
    });
    cpSync(join(root, 'games/assets'), join(sandbox, 'games/assets'), { recursive: true });
    cpSync(join(root, 'tests/fixtures'), join(sandbox, 'tests/fixtures'), { recursive: true });

    const projectArgs = ['--headless', '--path', projectPath];
    if (!run('Godot import', godot, [...projectArgs, '--editor', '--import'], 120000)) {
      return record('Godot tests', 'SKIP', 'Project import failed');
    }
    for (const file of testFiles('runtimes/godot/tests', '.gd')) {
      run(`Godot ${file}`, godot, [...projectArgs, '--script', `res://tests/${file}`], 120000);
    }
    const previousGodot = process.env.GODOT_BIN;
    process.env.GODOT_BIN = godot;
    try {
      if (hasSdk) run('Godot backend baseline', process.execPath, ['--test', 'tests/gh-46-godot-baseline.test.mjs'], 240000);
      else record('Godot backend baseline', 'SKIP', sdkRequired);
    } finally {
      if (previousGodot === undefined) delete process.env.GODOT_BIN;
      else process.env.GODOT_BIN = previousGodot;
    }
  } catch (error) {
    record('Godot', 'FAIL', error.message);
  } finally {
    rmSync(sandbox, { recursive: true, force: true });
  }
}

verifyGodot();

console.log('\n== Verification summary ==');
for (const { name, status, detail } of results) {
  console.log(`${status} ${name}${detail ? ` — ${detail}` : ''}`);
}
if (results.some(({ status }) => status === 'FAIL')) process.exitCode = 1;

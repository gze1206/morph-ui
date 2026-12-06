import { spawnSync } from 'node:child_process';
import { copyFileSync, cpSync, mkdirSync, readFileSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../', import.meta.url));
const project = fileURLToPath(new URL('./', import.meta.url));
const generated = join(project, 'Assets', 'MorphGenerated');
const documents = join(generated, 'Documents');
const assets = join(generated, 'games', 'assets', 'ui');
const benchmark = process.argv[2] === '--benchmark';
mkdirSync(documents, { recursive: true });
mkdirSync(assets, { recursive: true });

for (const asset of ['button', 'corner', 'gold', 'health-bar', 'health-fill', 'hero-portrait']) {
  copyFileSync(join(root, 'games', 'assets', 'ui', asset + '.png'), join(assets, asset + '.png'));
}

function run(command, args) {
  const result = spawnSync(command, args, { cwd: root, stdio: 'inherit', timeout: 300_000 });
  if (result.error) throw result.error;
  return result.status ?? 1;
}

const emitter = join(root, 'src', 'Morph.Emit.Uxml', 'Morph.Emit.Uxml.fsproj');
const fixtureRoot = join(root, 'tests', 'fixtures');
const fixtures = benchmark
  ? JSON.parse(readFileSync(join(fixtureRoot, 'phase2/cases.json'))).cases.filter(item => !item.variant)
  : ['behavior', 'hud', 'wire'].map(id => ({id, source: `uil-v1/${id}.json`}));
if (benchmark) cpSync(join(root, 'games/assets/ui'), assets, {recursive: true});
for (const {id, source} of fixtures) {
  const input = join(fixtureRoot, source);
  const outputs = ['.uxml', '.uss', '.events.json', '.bindings.json', '.diagnostics.json']
    .map(suffix => join(documents, id + suffix));
  const status = run('dotnet', ['run', '--project', emitter, '--', input, ...outputs]);
  if (status !== 0) process.exit(status);
}

if (benchmark) {
  if (!process.env.UNITY_EDITOR || !process.env.MORPH_BENCH_UNITY_OUTPUT) {
    throw new Error('Set UNITY_EDITOR and MORPH_BENCH_UNITY_OUTPUT.');
  }
  process.exitCode = run(process.env.UNITY_EDITOR, [
    '-batchmode', '-nographics', '-quit', '-projectPath', project,
    '-executeMethod', 'MorphUI.Editor.Phase2Benchmark.Measure', '-logFile', '-'
  ]);
} else if (process.argv[2] !== '--prepare') {
  const editor = process.env.UNITY_EDITOR;
  if (!editor) throw new Error('Set UNITY_EDITOR to the Unity Editor executable.');
  const results = join(project, 'TestResults.xml');
  const log = join(project, 'unity-tests.log');
  rmSync(results, { force: true });
  const status = run(editor, [
    '-batchmode', '-projectPath', project, '-runTests', '-testPlatform', 'EditMode',
    '-testResults', results, '-logFile', log,
  ]);
  try {
    const summary = readFileSync(results, 'utf8').match(/<test-run\b[^>]*>/)?.[0];
    console.log(summary);
    if (status !== 0) {
      const failures = readFileSync(results, 'utf8').matchAll(/<message><!\[CDATA\[([\s\S]*?)\]\]><\/message>/g);
      for (const failure of failures) console.error(failure[1]);
    }
    if (!summary?.includes('result="Passed"')) process.exitCode = 1;
  } catch (error) {
    console.error(`Unity did not produce test results. See ${log}. ${error.message}`);
    process.exitCode = 1;
  }
  if (status !== 0) process.exitCode = status;
}

import { spawnSync } from 'node:child_process';
import { copyFileSync, mkdirSync, readFileSync, readdirSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../', import.meta.url));
const project = fileURLToPath(new URL('./', import.meta.url));
const generated = join(project, 'Assets', 'MorphGenerated');
const documents = join(generated, 'Documents');
const assets = join(generated, 'games', 'assets', 'ui');
mkdirSync(documents, { recursive: true });
mkdirSync(assets, { recursive: true });

for (const asset of readdirSync(join(root, 'games', 'assets', 'ui')).filter(name => name.endsWith('.png'))) {
  copyFileSync(join(root, 'games', 'assets', 'ui', asset), join(assets, asset));
}

function run(command, args) {
  const result = spawnSync(command, args, { cwd: root, stdio: 'inherit', timeout: 300_000 });
  if (result.error) throw result.error;
  return result.status ?? 1;
}

const emitter = join(root, 'src', 'Morph.Emit.Uxml', 'Morph.Emit.Uxml.fsproj');
for (const [fixture, source] of Object.entries({ behavior: 'uil-v1/behavior.json', hud: 'uil-v1/hud.json', wire: 'uil-v1/wire.json', 'inventory-24': 'inventory/24-6.json', 'inventory-100': 'inventory/100-10.json' })) {
  const input = join(root, 'tests', 'fixtures', source);
  const outputs = ['.uxml', '.uss', '.events.json', '.bindings.json', '.diagnostics.json']
    .map(suffix => join(documents, fixture + suffix));
  const status = run('dotnet', ['run', '--project', emitter, '--', input, ...outputs]);
  if (status !== 0) process.exit(status);
}

if (process.argv[2] !== '--prepare') {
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


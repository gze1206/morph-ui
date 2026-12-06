import { test } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
test('GH-42 AC-4 both target assemblies produce identical UIL bytes', () => {
  const dir = mkdtempSync(join(tmpdir(), 'morph-gh42-'));
  try {
    for (const target of ['net11.0', 'netstandard2.1']) {
      const result = spawnSync('dotnet', ['run', '--project', 'tests/MultitargetFixture', `-p:CoreTarget=${target}`, '--', join(dir, target)], { encoding: 'utf8', timeout: 120000 });
      assert.equal(result.status, 0, `${target}: ${result.stderr}\n${result.stdout}`);
    }
    assert.match(readFileSync(join(dir, 'net11.0.tfm'), 'utf8'), /\.NETCoreApp,Version=v11\.0/);
    assert.match(readFileSync(join(dir, 'netstandard2.1.tfm'), 'utf8'), /\.NETStandard,Version=v2\.1/);
    assert.deepEqual(readFileSync(join(dir, 'net11.0')), readFileSync(join(dir, 'netstandard2.1')));
    assert.deepEqual(readFileSync(join(dir, 'net11.0.edge')), readFileSync(join(dir, 'netstandard2.1.edge')));
  } finally { rmSync(dir, { recursive: true, force: true }); }
});

test('GH-42 AC-4 fixture covers null, default and fractional values', () => {
  const dir = mkdtempSync(join(tmpdir(), 'morph-gh42-edge-'));
  try {
    const output = join(dir, 'edge');
    const result = spawnSync('dotnet', ['run', '--project', 'tests/MultitargetFixture', '-p:CoreTarget=net11.0', '--', output], { encoding: 'utf8', timeout: 120000 });
    assert.equal(result.status, 0, result.stderr);
    const raw = readFileSync(output + '.edge', 'utf8');
    assert.ok(!raw.includes('\r'));
    const doc = JSON.parse(raw);
    assert.equal(doc.root.children[0].layout.x, 2.5);
    assert.equal(doc.root.children[0].text, '');
    assert.ok(!Object.hasOwn(doc.root.children[0], 'icon'));
    assert.ok(!Object.hasOwn(doc.root.style, 'clip'));
  } finally { rmSync(dir, { recursive: true, force: true }); }
});

test('GH-42 AC-4 standard assembly works on .NET 10 host', t => {
  const runtimes = spawnSync('dotnet', ['--list-runtimes'], { encoding: 'utf8' });
  if (!/^Microsoft\.NETCore\.App 10\./m.test(runtimes.stdout)) return t.skip('.NET 10 runtime is not installed');
  const dir = mkdtempSync(join(tmpdir(), 'morph-gh42-host-'));
  try {
    for (const [runner, core] of [['net11.0', 'net11.0'], ['net10.0', 'netstandard2.1']]) {
      const result = spawnSync('dotnet', ['run', '--project', 'tests/MultitargetFixture', `-p:RunnerTarget=${runner}`, `-p:CoreTarget=${core}`, '--', join(dir, runner)], { encoding: 'utf8', timeout: 120000 });
      assert.equal(result.status, 0, result.stderr + result.stdout);
    }
    assert.equal(readFileSync(join(dir, 'net10.0.host'), 'utf8'), '10');
    assert.match(readFileSync(join(dir, 'net10.0.tfm'), 'utf8'), /\.NETStandard,Version=v2\.1/);
    for (const suffix of ['', '.edge']) assert.deepEqual(readFileSync(join(dir, 'net11.0' + suffix)), readFileSync(join(dir, 'net10.0' + suffix)));
  } finally { rmSync(dir, { recursive: true, force: true }); }
});

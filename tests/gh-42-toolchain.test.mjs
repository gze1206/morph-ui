import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
const read = p => readFileSync(new URL(`../${p}`, import.meta.url), 'utf8');

test('GH-42 AC-1 Core exposes both frameworks', () => {
  assert.match(read('src/Morph.Core/Morph.Core.fsproj'), /<TargetFrameworks>net11\.0;netstandard2\.1<\/TargetFrameworks>/);
});
test('GH-42 AC-2 tools and SDK use .NET 11', () => {
  assert.match(JSON.parse(read('global.json')).sdk.version, /^11\./);
  for (const p of ['src/Morph.Emit.Uxml/Morph.Emit.Uxml.fsproj', 'demo/hud/hud.fsproj', 'demo/inventory/inventory.fsproj', 'tests/Morph.Core.Tests/Morph.Core.Tests.fsproj', 'tests/Morph.Emit.Uxml.Tests/Morph.Emit.Uxml.Tests.fsproj'])
    assert.match(read(p), /<TargetFramework>net11\.0<\/TargetFramework>/, p);
});
test('GH-42 AC-3 CI uses global SDK on both systems', () => {
  const ci = read('.github/workflows/verify.yml');
  assert.match(ci, /os: \[windows-2025, ubuntu-24\.04\]/);
  assert.match(ci, /global-json-file: global\.json/);
  assert.match(ci, /node tools\/verify\.mjs/);
});
test('GH-42 AC-7 mise pins tools', () => {
  const mise = read('mise.toml');
  assert.match(mise, /dotnet\s*=\s*"11\.\d+\.\d+"/);
  assert.match(mise, /node\s*=\s*"22\.14\.0"/);
});
test('GH-42 AC-8 tool configuration is checked', async () => {
  const { checkVersions } = await import('../tools/check-tool-versions.mjs');
  const mise = read('mise.toml'), global = read('global.json'), ci = read('.github/workflows/verify.yml');
  assert.deepEqual(checkVersions(mise, global, ci), []);
  assert.notDeepEqual(checkVersions(mise, global.replace(/11\.\d+\.\d+/, '11.9.999'), ci), []);
  assert.notDeepEqual(checkVersions(mise, global, ci.replace('22.14.0', '22.14.1')), []);
});

test('GH-42 AC-8 rejects commented or unrelated setup inputs', async () => {
  const { checkVersions } = await import('../tools/check-tool-versions.mjs');
  const mise = read('mise.toml'), global = read('global.json'), ci = read('.github/workflows/verify.yml');
  const wrongDotnet = ci.replace('global-json-file: global.json', 'dotnet-version: 10.0.300\n          # global-json-file: global.json');
  assert.notDeepEqual(checkVersions(mise, global, wrongDotnet), []);
  const wrongNode = ci.replace("node-version: '22.14.0'", "node-version: '18.0.0'\n      - run: echo node-version: '22.14.0'");
  assert.notDeepEqual(checkVersions(mise, global, wrongNode), []);
  const unrelated = ci.replace("node-version: '22.14.0'", "# node-version: '22.14.0'");
  assert.notDeepEqual(checkVersions(mise, global, unrelated), []);
});

test('GH-42 AC-8 rejects a version under another step key', async () => {
  const { checkVersions } = await import('../tools/check-tool-versions.mjs');
  const ci = read('.github/workflows/verify.yml').replace("node-version: '22.14.0'", "unrelated: true\n        env:\n          node-version: '22.14.0'");
  assert.notDeepEqual(checkVersions(read('mise.toml'), read('global.json'), ci), []);
});

test('GH-42 AC-8 checks setup actions in named steps', async () => {
  const { checkVersions } = await import('../tools/check-tool-versions.mjs');
  const mise = read('mise.toml'), global = read('global.json'), original = read('.github/workflows/verify.yml');
  const marker = '- uses: actions/setup-node@';
  const index = original.lastIndexOf(marker);
  const named = original.slice(0, index) + original.slice(index).replace(marker, '- name: setup node\n        uses: actions/setup-node@');
  assert.deepEqual(checkVersions(mise, global, named), []);
  const changed = named.slice(0, named.lastIndexOf("node-version: '22.14.0'")) + named.slice(named.lastIndexOf("node-version: '22.14.0'")).replace("node-version: '22.14.0'", "node-version: '18.0.0'");
  assert.notDeepEqual(checkVersions(mise, global, changed), []);
  const namedDotnet = original.replace('- uses: actions/setup-dotnet@', '- name: setup dotnet\n        uses: actions/setup-dotnet@');
  assert.deepEqual(checkVersions(mise, global, namedDotnet), []);
  assert.notDeepEqual(checkVersions(mise, global, namedDotnet.replace('global-json-file: global.json', 'dotnet-version: 10.0.300')), []);
});

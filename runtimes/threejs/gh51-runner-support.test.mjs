import test from 'node:test';
import assert from 'node:assert/strict';
import {withDeadline} from './gh51-runner-support.mjs';
import {mkdtemp, readFile, rm, writeFile} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {spawnSync} from 'node:child_process';
import {fileURLToPath} from 'node:url';

// GH-51 AC-2: a stalled browser operation cannot wait indefinitely.
test('browser deadline rejects a stalled operation', async () => {
  await assert.rejects(withDeadline(new Promise(() => {}), 10), /timed out/);
});

// GH-51 AC-4: the runner records actual working-tree inputs, not caller-supplied identities.
test('wrapper runner records source and fixture fingerprints', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'gh51-provenance-'));
  try {
    const fake = join(dir, 'playwright.mjs');
    const output = join(dir, 'result.json');
    await writeFile(fake, `export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
      newPage: async () => ({goto: async () => {}, evaluate: async (_, group) => ({group, flattenStaticWrappers: false})})})};`);
    const runner = fileURLToPath(new URL('./gh51-browser-runner.mjs', import.meta.url));
    const run = spawnSync(process.execPath, [runner, 'unused', fake, output, 'pass-off'], {encoding: 'utf8', timeout: 30000});
    assert.equal(run.status, 0, run.stderr);
    const result = JSON.parse(await readFile(output, 'utf8'));
    assert.match(result.sourceCommit, /^(?:[a-f0-9]{40}|[a-f0-9]{64})$/);
    assert.equal(typeof result.sourceClean, 'boolean');
    for (const key of ['artifactSha256', 'fixtureSha256', 'replaySha256']) assert.match(result[key], /^[a-f0-9]{64}$/);
    assert.match(result.artifactFiles['runtimes/threejs/builder.js'], /^[a-f0-9]{64}$/);
    assert.equal(result.flattenStaticWrappers, false);
    const streamed = spawnSync(process.execPath, [runner, 'unused', fake, '-', 'pass-off'], {encoding: 'utf8', timeout: 30000});
    assert.equal(streamed.status, 0, streamed.stderr);
    const stdout = JSON.parse(streamed.stdout);
    assert.equal(stdout.group, 'pass-off');
    assert.equal(stdout.fixtureSha256, result.fixtureSha256);
  } finally { await rm(dir, {recursive: true, force: true}); }
});

// GH-51 AC-3 AC-4: the HUD workload fingerprints its document and every image it loads.
test('HUD runner records the HUD document and image fingerprints', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'gh51-hud-provenance-'));
  try {
    const fake = join(dir, 'playwright.mjs');
    await writeFile(fake, `export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
      newPage: async () => ({goto: async () => {}, evaluate: async (_, group) => ({group, workload: 'hud'})})})};`);
    const runner = fileURLToPath(new URL('./gh51-browser-runner.mjs', import.meta.url));
    const run = spawnSync(process.execPath, [runner, 'unused', fake, '-', 'manual-optimized', 'hud'], {encoding: 'utf8', timeout: 30000});
    assert.equal(run.status, 0, run.stderr);
    const result = JSON.parse(run.stdout);
    assert.equal(result.group, 'manual-optimized');
    assert.deepEqual(Object.keys(result.fixtureFiles), ['tests/fixtures/uil-v1/hud.json',
      ...['hero-portrait', 'health-bar', 'health-fill', 'gold', 'button', 'corner'].map(name => `games/assets/ui/${name}.png`)]);
    assert.match(result.artifactFiles['runtimes/threejs/benchmark-manual-hud.js'], /^[a-f0-9]{64}$/);
    const missingGroup = spawnSync(process.execPath, [runner, 'unused', fake, '-', '', 'hud'], {encoding: 'utf8', timeout: 30000});
    assert.notEqual(missingGroup.status, 0);
  } finally { await rm(dir, {recursive: true, force: true}); }
});

// GH-51 AC-3 AC-4: inventory workloads fingerprint their document and the images the replay loads.
test('inventory runner records the inventory document and image fingerprints', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'gh51-inventory-provenance-'));
  try {
    const fake = join(dir, 'playwright.mjs');
    await writeFile(fake, `export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
      newPage: async () => ({goto: async () => {}, evaluate: async (_, args) => ({args})})})};`);
    const runner = fileURLToPath(new URL('./gh51-browser-runner.mjs', import.meta.url));
    const run = spawnSync(process.execPath, [runner, 'unused', fake, '-', 'pass-on', 'inventory-24'], {encoding: 'utf8', timeout: 30000});
    assert.equal(run.status, 0, run.stderr);
    const result = JSON.parse(run.stdout);
    assert.deepEqual(result.args, ['pass-on', 'inventory-24']);
    assert.deepEqual(Object.keys(result.fixtureFiles), ['tests/fixtures/inventory/24-6.json', 'games/assets/ui/panel-frame-small.png', 'games/assets/items/sword.png']);
    assert.match(result.artifactFiles['runtimes/threejs/benchmark-manual-inventory.js'], /^[a-f0-9]{64}$/);
    const hundred = JSON.parse(spawnSync(process.execPath, [runner, 'unused', fake, '-', 'pass-off', 'inventory-100'], {encoding: 'utf8', timeout: 30000}).stdout);
    assert.deepEqual(Object.keys(hundred.fixtureFiles), ['tests/fixtures/inventory/100-10.json', 'games/assets/ui/panel-frame-small.png']);
  } finally { await rm(dir, {recursive: true, force: true}); }
});

// GH-51 AC-9 AC-16: the runner records whether Tab passes over the collector's canvas between two host controls
// (hostFocus). This says nothing about MorphUI focus wiring, which the measured path does not use, so the runner leaves
// the collector's unverified list and readiness as they are. A failed probe is recorded by a short code, not by its message.
test('GH-51 AC-9: the wrapper runner records host focus pass-through without changing readiness', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'gh51-host-focus-'));
  try {
    const runner = fileURLToPath(new URL('./gh51-browser-runner.mjs', import.meta.url));
    // `order` is the focus sequence Tab walks; Shift+Tab walks it back. `throwOn` makes one call fail.
    const fake = async (name, {order = ['gh51-before', 'gh51-after'], back = null, attached = true, throwOn = null}) => {
      const path = join(dir, name);
      await writeFile(path, `let index = 0;
        const order = ${JSON.stringify(order)}, back = ${JSON.stringify(back)}, attached = ${JSON.stringify(attached)}, throwOn = ${JSON.stringify(throwOn)};
        export const chromium = {launch: async () => ({version: () => 'fake', close: async () => {},
          newPage: async () => ({goto: async () => {},
            focus: async () => { if (throwOn === 'focus') throw new Error('C:/Users/someone/private/path'); index = 0; },
            keyboard: {press: async key => { index = key === 'Tab' ? Math.min(index + 1, order.length - 1) : Math.max(index - 1, 0); }},
            evaluate: async (_, arg) => {
              if (arg === 'focus:setup') return null;
              if (arg === 'focus:attached') return attached;
              if (arg === 'focus:active') return index === 0 && back ? back : order[index];
              return {group: arg, workload: 'wrappers', unverified: ['non-drawn-wrapper-identity'], measurementReady: false};
            }})})};`);
      const run = spawnSync(process.execPath, [runner, 'unused', path, '-', 'pass-on'], {encoding: 'utf8', timeout: 30000});
      assert.equal(run.status, 0, run.stderr);
      return JSON.parse(run.stdout);
    };
    const passed = await fake('pass.mjs', {});
    assert.deepEqual(passed.hostFocus, {forward: 'gh51-after', backward: 'gh51-before', canvasAttached: true});
    assert.deepEqual([passed.unverified, passed.measurementReady, passed.focus], [['non-drawn-wrapper-identity'], false, undefined]);
    assert.equal((await fake('back.mjs', {back: 'gh51-canvas-slot'})).hostFocus.backward, 'gh51-canvas-slot');
    assert.equal((await fake('detached.mjs', {attached: false})).hostFocus.canvasAttached, false);
    const failed = await fake('throw.mjs', {throwOn: 'focus'});
    assert.deepEqual(failed.hostFocus, {error: 'probe-failed'});
    assert.deepEqual([failed.unverified, failed.measurementReady], [['non-drawn-wrapper-identity'], false]);
  } finally { await rm(dir, {recursive: true, force: true}); }
});

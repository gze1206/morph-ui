import assert from 'node:assert/strict';
import { existsSync } from 'node:fs';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';

import { chromium } from 'playwright-core';

async function openPlayground(t, extraArgs = []) {
  assert.ok(existsSync(new URL('./build.mjs', import.meta.url)), 'public build entry point exists');
  const { buildPublicPlayground } = await import('./build.mjs');
  const { servePublicPlayground } = await import('./serve.mjs');
  const directory = await mkdtemp(join(tmpdir(), 'morph-public-'));
  t.after(() => rm(directory, { recursive: true, force: true }));
  await buildPublicPlayground(directory);
  const server = await servePublicPlayground(directory);
  t.after(() => server.close());
  const browser = await chromium.launch({
    executablePath: process.env.MORPH_CHROMIUM_PATH || undefined,
    args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader', ...extraArgs],
  });
  t.after(() => browser.close());
  const page = await browser.newPage({ viewport: { width: 1366, height: 768 }, deviceScaleFactor: 2 });
  page.setDefaultTimeout(5000);
  return { browser, page, url: server.url };
}

test('GH-6 AC-1 edits both examples, renders WebGL, and downloads current UIL', async t => {
  const { page, url } = await openPlayground(t);
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  const worker = page.waitForEvent('worker');
  await page.goto(url);
  await worker;
  const source = page.getByRole('textbox', { name: 'DSL 소스' });
  const status = page.getByRole('status');
  const downloadButton = page.getByRole('button', { name: 'UIL 다운로드' });
  await status.getByText('컴파일 완료 · hud').waitFor();
  assert.ok(await page.locator('canvas').isVisible());
  const hudFrame = await page.locator('canvas').screenshot();

  await page.getByRole('combobox', { name: '예제' }).selectOption('inventory');
  await status.getByText(/컴파일 완료 · inventory/).waitFor();
  assert.notDeepEqual(await page.locator('canvas').screenshot(), hudFrame);
  const original = await source.inputValue();
  await source.fill(original.replace(/^ui \S+/, 'ui edited'));
  assert.ok(await downloadButton.isDisabled());
  await page.getByRole('button', { name: '컴파일', exact: true }).click();
  await status.getByText('컴파일 완료 · edited').waitFor();
  const downloadPromise = page.waitForEvent('download');
  await downloadButton.click();
  const download = await downloadPromise;
  assert.equal(download.suggestedFilename(), 'morph-ui.uil.json');
  const doc = JSON.parse(await readFile(await download.path(), 'utf8'));
  assert.equal(doc.name, 'edited');
  assert.equal(doc.version, 1);
  assert.ok(doc.root.children.length);
  await page.reload();
  await status.getByText('컴파일 완료 · hud').waitFor();
  assert.match(await source.inputValue(), /^ui hud /);
  await page.setViewportSize({ width: 320, height: 800 });
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
  assert.deepEqual(errors, []);
});

test('GH-6 AC-3 bounds resources, keeps the last good frame, and resumes without external requests', async t => {
  const { servedFiles } = await import('./build.mjs');
  const { page, url } = await openPlayground(t);
  const requests = [];
  const failures = [];
  page.on('request', request => requests.push(request.url()));
  page.on('pageerror', error => failures.push(error.message));
  await page.addInitScript(() => {
    window.holdWorkerMessage = false;
    window.Worker = class extends Worker {
      postMessage(...args) {
        if (!window.holdWorkerMessage) super.postMessage(...args);
      }
    };
  });
  await page.goto(url);
  const status = page.locator('#result');
  await status.getByText('컴파일 완료 · hud').waitFor();
  await page.waitForLoadState('networkidle');
  const preview = page.locator('canvas');
  const lastGood = await preview.screenshot();
  const source = page.getByRole('textbox', { name: 'DSL 소스' });
  const compile = page.getByRole('button', { name: '컴파일', exact: true });
  const download = page.getByRole('button', { name: 'UIL 다운로드' });
  const original = await source.inputValue();
  const rejected = [
    ['ui too-wide 2049 1 { panel { size 1 1; } }', 'viewport-limit'],
    ['ui too-small 0.5 1 { panel { size 1 1; } }', 'viewport-limit'],
    ['ui budget 64 64 { panel { size 64 64; label { size 2048 1025; text "test"; } } }', 'text-pixels-limit'],
    ['ui budget 64 64 { panel { size 8193 1; } }', 'layout-limit'],
    ['ui budget 64 64 { panel { size 64 64;' + ' panel { image "gold"; size 1 1; }'.repeat(65) + '} }', 'image-count-limit'],
    ['# ' + '가'.repeat(21845), 'source-limit'],
    ['ui test 64 64 { panel { size 1 1; image "unregistered"; } }', 'invalid-value'],
  ];
  for (const [input, diagnostic] of rejected) {
    await source.fill(input);
    await compile.click();
    await status.getByText('컴파일 중').waitFor({ state: 'hidden' });
    assert.match(await status.textContent(), new RegExp(diagnostic));
    assert.ok(await download.isDisabled());
    assert.deepEqual(await preview.screenshot(), lastGood);
  }

  await page.evaluate(() => { window.holdWorkerMessage = true; });
  await source.fill(original);
  await compile.click();
  await page.getByRole('button', { name: '취소' }).click();
  await status.getByText('컴파일을 취소했습니다.').waitFor();
  await compile.click();
  await status.getByText(/제한 시간/).waitFor();
  assert.deepEqual(await preview.screenshot(), lastGood);
  await page.evaluate(() => { window.holdWorkerMessage = false; });
  await compile.click();
  await status.getByText('컴파일 완료 · hud').waitFor();
  assert.ok(await download.isEnabled());
  const allocation = await preview.evaluate(canvas => [canvas.width, canvas.height]);
  assert.ok(allocation.every(value => value <= 1280));
  assert.equal(allocation[0], await preview.evaluate(canvas => canvas.parentElement.clientWidth));

  assert.ok(requests.some(request => new URL(request).pathname.endsWith('/hero-portrait.png')));
  assert.ok(requests.every(request => new URL(request).origin === new URL(url).origin));
  assert.ok(requests.every(request => {
    const path = new URL(request).pathname;
    return path === '/' || servedFiles.has(path.slice(1));
  }));
  assert.equal(await page.evaluate(async () => {
    try {
      await fetch('./asset-credits.txt');
      return 'allowed';
    } catch {
      return 'blocked';
    }
  }), 'blocked');
  assert.deepEqual(failures, []);
});

test('GH-6 AC-3 samples isolated Chromium page memory', { skip: !process.env.MORPH_MEASURE_MEMORY }, async t => {
  const { browser, page, url } = await openPlayground(t, ['--enable-blink-features=ForceEagerMeasureMemory']);
  const result = page.locator('#result');
  const source = page.getByRole('textbox', { name: 'DSL 소스' });
  const compile = page.getByRole('button', { name: '컴파일', exact: true });
  const boundary = 'ui boundary 2048 1024 { panel { size 2048 1024; label { size 2048 1024; text "budget"; } } }';
  const samples = { hud: [], inventory: [], boundary: [] };
  async function sample(name) {
    await result.getByText('컴파일 완료 · ' + name).waitFor();
    await page.waitForLoadState('networkidle');
    samples[name].push(await page.evaluate(async () => {
      if (!crossOriginIsolated || !performance.measureUserAgentSpecificMemory) {
        throw new Error('The browser does not expose isolated page memory measurements.');
      }
      return (await performance.measureUserAgentSpecificMemory()).bytes;
    }));
  }
  for (let trial = 0; trial < 5; trial++) {
    await page.goto(url);
    await sample('hud');
    await page.getByRole('combobox', { name: '예제' }).selectOption('inventory');
    await sample('inventory');
    await source.fill(boundary);
    await compile.click();
    await sample('boundary');
  }
  t.diagnostic(JSON.stringify({ browser: browser.version(), samples }));
});

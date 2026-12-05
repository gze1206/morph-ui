import assert from 'node:assert/strict';
import { existsSync } from 'node:fs';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';

import { chromium } from 'playwright-core';

async function openPlayground(t) {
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
    args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader'],
  });
  t.after(() => browser.close());
  const page = await browser.newPage();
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
  assert.deepEqual(errors, []);
});

test('GH-6 AC-3 bounds resources, keeps the last good frame, and resumes without external requests', async t => {
  const { page, url } = await openPlayground(t);
  const requests = [];
  const failures = [];
  page.on('request', request => requests.push(request.url()));
  page.on('pageerror', error => failures.push(error.message));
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

  const workerRoute = '**/public-playground/compile-worker.mjs';
  await page.route(workerRoute, route => route.fulfill({
    contentType: 'text/javascript',
    body: 'self.addEventListener("message", () => {});',
  }));
  await source.fill(original);
  await compile.click();
  await page.getByRole('button', { name: '취소' }).click();
  await status.getByText('컴파일을 취소했습니다.').waitFor();
  await compile.click();
  await status.getByText(/제한 시간/).waitFor();
  assert.deepEqual(await preview.screenshot(), lastGood);
  await page.unroute(workerRoute);
  await compile.click();
  await status.getByText('컴파일 완료 · hud').waitFor();
  assert.ok(await download.isEnabled());
  const allocation = await preview.evaluate(canvas => [canvas.width, canvas.height]);
  assert.ok(allocation.every(value => value <= 1280));

  assert.ok(requests.some(request => new URL(request).pathname.endsWith('/hero-portrait.png')));
  assert.ok(requests.every(request => new URL(request).origin === new URL(url).origin));
  assert.ok(requests.every(request => !new URL(request).pathname.startsWith('/api/')));
  assert.deepEqual(failures, []);
});

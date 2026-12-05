import assert from 'node:assert/strict';
import { existsSync } from 'node:fs';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';

import { chromium } from 'playwright-core';

test('GH-6 AC-1 edits both examples, renders WebGL, and downloads current UIL', async t => {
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
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  const worker = page.waitForEvent('worker');
  await page.goto(server.url);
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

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

function contrast(first, second) {
  function luminance(color) {
    const rgb = color.match(/^rgb\((\d+), (\d+), (\d+)\)$/);
    assert.ok(rgb, 'expected an opaque computed sRGB color: ' + color);
    const [r, g, b] = rgb.slice(1).map(value => {
      const channel = Number(value) / 255;
      return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4;
    });
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  }
  const colors = [luminance(first), luminance(second)];
  return (Math.max(...colors) + 0.05) / (Math.min(...colors) + 0.05);
}

test('GH-6 AC-1 keeps editor text, boundary, and focus contrast in both themes', async t => {
  const { page, url } = await openPlayground(t);
  await page.goto(url);
  const source = page.getByRole('textbox', { name: 'DSL 소스' });
  for (const colorScheme of ['dark', 'light']) {
    await page.emulateMedia({ colorScheme });
    await source.evaluate(editor => editor.blur());
    const colors = await source.evaluate(editor => {
      const style = getComputedStyle(editor);
      return {
        scheme: style.colorScheme,
        panel: getComputedStyle(editor.closest('.pane')).backgroundColor,
        border: style.borderTopColor,
        background: style.backgroundColor,
        text: style.color,
      };
    });
    await source.focus();
    const focus = await source.evaluate(editor => {
      const style = getComputedStyle(editor);
      return { color: style.outlineColor, style: style.outlineStyle };
    });
    const ratios = {
      borderPanel: contrast(colors.border, colors.panel),
      borderEditor: contrast(colors.border, colors.background),
      editorText: contrast(colors.text, colors.background),
      focusPanel: contrast(focus.color, colors.panel),
    };
    t.diagnostic(JSON.stringify({ colorScheme, ...ratios }));
    for (const [pair, min] of Object.entries({ borderPanel: 3, borderEditor: 3, editorText: 4.5, focusPanel: 3 })) {
      assert.ok(ratios[pair] >= min, colorScheme + ' ' + pair + ' ' + ratios[pair].toFixed(2) + ':1');
    }
    assert.equal(colors.scheme, colorScheme);
    assert.equal(focus.style, 'solid');
  }
});

test('GH-6 AC-1 edits both examples, renders WebGL, and downloads current UIL', async t => {
  const { page, url } = await openPlayground(t);
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  const worker = page.waitForEvent('worker');
  await page.goto(url);
  await worker;
  const source = page.getByRole('textbox', { name: 'DSL 소스' });
  const status = page.getByRole('status');
  const compile = page.getByRole('button', { name: '컴파일', exact: true });
  const downloadButton = page.getByRole('button', { name: 'UIL 다운로드' });
  const preview = page.locator('canvas');

  async function editAndDownload(name, from, to) {
    await status.getByText('컴파일 완료 · ' + name).waitFor();
    await page.waitForLoadState('networkidle');
    const baseline = await preview.screenshot();
    const original = await source.inputValue();
    assert.ok(original.includes(from));
    await source.fill(original.replace(from, to));
    assert.ok(await downloadButton.isDisabled());
    await compile.click();
    await status.getByText('컴파일 완료 · ' + name).waitFor();
    await page.waitForLoadState('networkidle');
    assert.notDeepEqual(await preview.screenshot(), baseline);
    const downloadPromise = page.waitForEvent('download');
    await downloadButton.click();
    const download = await downloadPromise;
    assert.equal(download.suggestedFilename(), 'morph-ui.uil.json');
    const doc = JSON.parse(await readFile(await download.path(), 'utf8'));
    assert.equal(doc.name, name);
    assert.equal(doc.version, 1);
    return doc.root.children;
  }

  const hud = await editAndDownload('hud', '골드 {gold} G', '보상 {gold} G');
  const resources = hud.find(node => node.id.endsWith('/nresources'));
  assert.equal(resources.children.find(node => node.id.endsWith('/ngold')).bind.text, '보상 {gold} G');
  await page.getByRole('combobox', { name: '예제' }).selectOption('inventory');
  const inventory = await editAndDownload('inventory', '#FFE5A0', '#FF77C8');
  const popup = inventory.find(node => node.id.endsWith('/npopup'));
  assert.equal(popup.children.find(node => node.id.endsWith('/ntitle')).style.color, '#FF77C8');
  await page.reload();
  await status.getByText('컴파일 완료 · hud').waitFor();
  assert.match(await source.inputValue(), /^ui hud /);
  assert.match(await source.inputValue(), /골드 \{gold\} G/);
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
  await compile.focus();
  await page.keyboard.press('Enter');
  await page.keyboard.press('Tab');
  assert.equal(await page.evaluate(() => document.activeElement.id), 'cancel');
  await page.keyboard.press('Enter');
  await status.getByText('컴파일을 취소했습니다.').waitFor();
  assert.equal(await page.evaluate(() => document.activeElement.id), 'compile');
  await compile.click();
  await status.getByText(/제한 시간/).waitFor();
  assert.deepEqual(await preview.screenshot(), lastGood);
  await page.evaluate(() => { window.holdWorkerMessage = false; });
  await compile.click();
  await status.getByText('컴파일 완료 · hud').waitFor();
  assert.ok(await download.isEnabled());
  const allocation = await preview.evaluate(canvas => [canvas.width, canvas.height]);
  assert.equal(allocation[0], await preview.evaluate(canvas => canvas.parentElement.clientWidth));
  await page.locator('#preview').evaluate(container => {
    container.style.width = '1600px';
  });
  assert.ok(await page.locator('#preview').evaluate(container => container.clientWidth > 1280));
  await page.waitForFunction(() => document.querySelector('#preview canvas').width === 1280);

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

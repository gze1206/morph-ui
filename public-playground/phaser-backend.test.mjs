import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';

test('GH-46 AC-10 Phaser scene renders clipped pixels and dispatches pointer input', async t => {
  const files = new Map([
    ['/phaser.js', new URL('./node_modules/phaser/dist/phaser.min.js', import.meta.url)],
    ['/runtimes/phaser/backend.mjs', new URL('../runtimes/phaser/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/backend.mjs', new URL('../runtimes/canvas/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/resources.mjs', new URL('../runtimes/canvas/resources.mjs', import.meta.url)],
    ['/runtimes/canvas/capabilities.mjs', new URL('../runtimes/canvas/capabilities.mjs', import.meta.url)],
    ['/runtimes/threejs/uil-loader.js', new URL('../runtimes/threejs/uil-loader.js', import.meta.url)],
  ]);
  const server = createServer(async (req, res) => {
    if (req.url === '/') { res.writeHead(200, { 'content-type': 'text/html' }); res.end('<div id="game"></div>'); return; }
    const file = files.get(req.url);
    if (!file) { res.writeHead(404); res.end(); return; }
    try { res.writeHead(200, { 'content-type': 'text/javascript' }); res.end(await readFile(file)); }
    catch { res.destroy(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  let browser;
  t.after(async () => {
    try { if (browser) await browser.close(); }
    finally {
      server.closeAllConnections();
      await new Promise(resolve => server.close(resolve));
    }
  });
  browser = await chromium.launch({ executablePath: process.env.MORPH_CHROMIUM_PATH || undefined });
  const page = await browser.newPage({ deviceScaleFactor: 2 });
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  await page.addScriptTag({ url: '/phaser.js' });
  await page.evaluate(async () => {
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const doc = { version: 1, name: 'browser', viewport: { width: 100, height: 80 }, root: {
      id: 'root', kind: 'panel', layout: { x: -10, y: -10, width: 140, height: 120 }, style: { background: '#ff0000' }, children: [
        { id: 'button', kind: 'button', text: '', layout: { x: 20, y: 20, width: 30, height: 20 }, style: { background: '#0000ff' }, events: { click: 'open' }, children: [] },
      ],
    } };
    window.game = new Phaser.Game({
      type: Phaser.CANVAS, width: 120, height: 100, transparent: true, parent: 'game', audio: { noAudio: true },
      scene: { create() {
        const result = createPhaserBackend(doc, { scene: this, required: [{ name: 'morph.render', version: 1 }, { name: 'morph.pointer', version: 1 }] });
        if (!result.ok) { window.failure = JSON.stringify(result.diagnostic); return; }
        const instance = result.instance;
        const rendered = instance.render();
        if (!rendered.ok) { window.failure = JSON.stringify(rendered.diagnostic); return; }
        this.input.on('pointerdown', pointer => { window.observedClick = instance.clickAt(pointer.x, pointer.y); });
        window.ready = true;
      } },
    });
  });
  await page.waitForFunction(() => window.ready || window.failure);
  assert.equal(await page.evaluate(() => window.failure), undefined);
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  const pixels = await page.evaluate(() => {
    const context = window.game.canvas.getContext('2d');
    return [[5, 5], [15, 15], [110, 5]].map(([x, y]) => [...context.getImageData(x, y, 1, 1).data]);
  });
  assert.deepEqual(pixels, [[255, 0, 0, 255], [0, 0, 255, 255], [0, 0, 0, 0]]);
  await page.locator('canvas').click({ position: { x: 15, y: 15 } });
  await page.waitForFunction(() => window.observedClick !== undefined);
  assert.deepEqual(await page.evaluate(() => window.observedClick), { id: 'button', event: 'open' });
});

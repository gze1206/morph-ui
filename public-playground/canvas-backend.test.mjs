import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';
import { launchTestBrowser } from './browser-test-support.mjs';

test('GH-46 AC-10 Canvas clips pixels and handles browser pointer coordinates', async t => {
  const files = new Map([
    ['/runtimes/canvas/backend.mjs', new URL('../runtimes/canvas/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/resources.mjs', new URL('../runtimes/canvas/resources.mjs', import.meta.url)],
    ['/runtimes/canvas/capabilities.mjs', new URL('../runtimes/canvas/capabilities.mjs', import.meta.url)],
    ['/runtimes/threejs/uil-loader.js', new URL('../runtimes/threejs/uil-loader.js', import.meta.url)],
  ]);
  const server = createServer(async (req, res) => {
    if (req.url === '/') { res.writeHead(200, { 'content-type': 'text/html' }); res.end('<canvas id="view" width="120" height="100"></canvas>'); return; }
    const file = files.get(req.url);
    if (!file) { res.writeHead(404); res.end(); return; }
    try { res.writeHead(200, { 'content-type': 'text/javascript' }); res.end(await readFile(file)); }
    catch { res.destroy(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const browser = await launchTestBrowser(t, server, () => chromium.launch({ executablePath: process.env.MORPH_CHROMIUM_PATH || undefined }));
  const page = await browser.newPage({ deviceScaleFactor: 2 });
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  const initial = await page.evaluate(async () => {
    const { createCanvasBackend } = await import('/runtimes/canvas/backend.mjs');
    const canvas = document.querySelector('#view');
    const context = canvas.getContext('2d');
    const doc = { version: 1, name: 'browser', viewport: { width: 100, height: 80 }, root: {
      id: 'root', kind: 'panel', layout: { x: -10, y: -10, width: 140, height: 120 }, style: { background: '#ff0000' }, children: [
        { id: 'button', kind: 'button', text: '', layout: { x: 20, y: 20, width: 30, height: 20 }, style: { background: '#0000ff' }, events: { click: 'open' }, children: [] },
      ],
    } };
    const result = createCanvasBackend(doc, { context, required: [{ name: 'morph.render', version: 1 }, { name: 'morph.pointer', version: 1 }] });
    if (!result.ok) throw new Error(JSON.stringify(result.diagnostic));
    const instance = result.instance;
    const rendered = instance.render();
    if (!rendered.ok) throw new Error(JSON.stringify(rendered.diagnostic));
    canvas.addEventListener('pointerdown', event => {
      const rect = canvas.getBoundingClientRect();
      window.observedClick = instance.clickAt((event.clientX - rect.left) * canvas.width / rect.width, (event.clientY - rect.top) * canvas.height / rect.height);
    });
    return [context.getImageData(5, 5, 1, 1).data, context.getImageData(15, 15, 1, 1).data, context.getImageData(110, 5, 1, 1).data].map(pixel => [...pixel]);
  });
  assert.deepEqual(initial, [[255, 0, 0, 255], [0, 0, 255, 255], [0, 0, 0, 0]]);
  await page.locator('#view').click({ position: { x: 15, y: 15 } });
  assert.deepEqual(await page.evaluate(() => window.observedClick), { id: 'button', event: 'open' });
});

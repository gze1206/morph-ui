import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';
import { launchTestBrowser } from './browser-test-support.mjs';

test('GH-46 AC-10 Canvas text host measures and draws with the same browser font', async t => {
  const files = new Map([
    ['/runtimes/canvas/backend.mjs', new URL('../runtimes/canvas/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/resources.mjs', new URL('../runtimes/canvas/resources.mjs', import.meta.url)],
    ['/runtimes/canvas/capabilities.mjs', new URL('../runtimes/canvas/capabilities.mjs', import.meta.url)],
    ['/runtimes/threejs/uil-loader.js', new URL('../runtimes/threejs/uil-loader.js', import.meta.url)],
  ]);
  const server = createServer(async (req, res) => {
    if (req.url === '/') { res.writeHead(200, { 'content-type': 'text/html' }); res.end('<canvas width="100" height="80"></canvas>'); return; }
    const file = files.get(req.url);
    if (!file) { res.writeHead(404); res.end(); return; }
    try { res.writeHead(200, { 'content-type': 'text/javascript' }); res.end(await readFile(file)); }
    catch { res.destroy(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const browser = await launchTestBrowser(t, server, () => chromium.launch({ executablePath: process.env.MORPH_CHROMIUM_PATH || undefined }));
  const page = await browser.newPage();
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  const observed = await page.evaluate(async () => {
    const { createCanvasBackend } = await import('/runtimes/canvas/backend.mjs');
    const canvas = document.querySelector('canvas');
    const context = canvas.getContext('2d');
    const doc = { version: 1, name: 'text', viewport: { width: 100, height: 80 }, root: {
      id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, children: [
        { id: 'caption', kind: 'label', text: 'Hello world', layout: { x: 5, y: 5, width: 40, height: 20 }, style: { color: '#ff0000', fontSize: 12 }, children: [] },
      ],
    } };
    let measuredPolicy, drawnPolicy;
    const host = {
      status() { return document.fonts.check('12px sans-serif') ? 'ready' : 'pending'; },
      measure(policy, text) {
        measuredPolicy = policy;
        context.font = `${policy.fontSize * policy.scale}px sans-serif`;
        return { width: Math.min(context.measureText(text).width, policy.wrapWidth), height: policy.fontSize * policy.scale };
      },
      draw(policy, text, size, box, ctx, style) {
        drawnPolicy = policy;
        ctx.font = `${policy.fontSize * policy.scale}px sans-serif`;
        ctx.fillStyle = style.color;
        ctx.textBaseline = 'top';
        ctx.fillText(text, box.x, box.y, policy.wrapWidth);
      },
    };
    const created = createCanvasBackend(doc, { context, required: [{ name: 'ext.morph.text', version: 1 }], text: { host, fontId: 'sans-serif' } });
    if (!created.ok) throw new Error(JSON.stringify(created.diagnostic));
    const result = created.instance.render();
    if (!result.ok) throw new Error(JSON.stringify(result.diagnostic));
    const pixels = context.getImageData(0, 0, 100, 80).data;
    let inside = 0, outside = 0;
    for (let y = 0; y < 80; y++) for (let x = 0; x < 100; x++) {
      if (pixels[(y * 100 + x) * 4 + 3]) {
        if (x >= 5 && x < 45 && y >= 5 && y < 25) inside++; else outside++;
      }
    }
    created.instance.dispose();
    return { samePolicy: measuredPolicy === drawnPolicy, wrapWidth: measuredPolicy.wrapWidth, inside, outside };
  });
  assert.equal(observed.samePolicy, true);
  assert.equal(observed.wrapWidth, 40);
  assert.ok(observed.inside > 0);
  assert.equal(observed.outside, 0);
});

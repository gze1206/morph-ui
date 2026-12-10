import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';
import { launchTestBrowser } from './browser-test-support.mjs';

test('GH-46 AC-10 Canvas renders a borrowed image and releases its owned lease', async t => {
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
    const context = document.querySelector('canvas').getContext('2d');
    context.fillStyle = '#0000ff'; context.fillRect(0, 0, 100, 80);
    const doc = { version: 1, name: 'image', viewport: { width: 100, height: 80 }, root: {
      id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, children: [
        { id: 'art', kind: 'panel', layout: { x: 10, y: 10, width: 30, height: 20 }, style: { image: 'green' }, children: [] },
      ],
    } };
    const result = createCanvasBackend(doc, { context, images: true, required: [{ name: 'ext.morph.image', version: 1 }] });
    if (!result.ok) throw new Error(JSON.stringify(result.diagnostic));
    const instance = result.instance;
    const pending = instance.render();
    const before = [...context.getImageData(15, 15, 1, 1).data];
    const image = document.createElement('canvas'); image.width = 2; image.height = 2;
    const imageContext = image.getContext('2d'); imageContext.fillStyle = '#00ff00'; imageContext.fillRect(0, 0, 2, 2);
    let releases = 0;
    const slot = instance.resourcesFor('art');
    slot.complete(slot.begin('green'), { kind: 'success', lease: { resource: image, release() { releases++; } } });
    const rendered = instance.render();
    const after = [...context.getImageData(15, 15, 1, 1).data];
    const outside = [...context.getImageData(45, 15, 1, 1).data];
    const slicedDoc = structuredClone(doc);
    slicedDoc.root.children[0].style.imageSlice = [1, 1, 1, 1];
    if (!instance.replace(slicedDoc).ok) throw new Error('Nine-slice replacement failed.');
    const sliced = document.createElement('canvas'); sliced.width = 4; sliced.height = 4;
    const pixels = sliced.getContext('2d');
    pixels.fillStyle = '#00ff00'; pixels.fillRect(0, 0, 4, 4);
    for (const [x, y, color] of [[0, 0, '#ff0000'], [3, 0, '#0000ff'], [0, 3, '#ffff00'], [3, 3, '#ffffff']]) {
      pixels.fillStyle = color; pixels.fillRect(x, y, 1, 1);
    }
    context.imageSmoothingEnabled = false;
    slot.complete(slot.begin('green'), { kind: 'success', lease: { resource: sliced, release() { releases++; } } });
    if (!instance.render().ok) throw new Error('Nine-slice rendering failed.');
    const corners = [[10, 10], [39, 10], [10, 29], [39, 29], [20, 20]].map(([x, y]) => [...context.getImageData(x, y, 1, 1).data]);
    const tintedDoc = structuredClone(doc);
    tintedDoc.root.children[0].style.imageTint = '#8040ff80';
    const tintReplacement = instance.replace(tintedDoc);
    let tinted;
    if (tintReplacement.ok) {
      const source = document.createElement('canvas'); source.width = 1; source.height = 1;
      const pixels = source.getContext('2d');
      const pixel = pixels.createImageData(1, 1); pixel.data.set([200, 100, 52, 128]); pixels.putImageData(pixel, 0, 0);
      slot.complete(slot.begin('green'), { kind: 'success', lease: { resource: source, release() { releases++; } } });
      if (!instance.render().ok) throw new Error('Tinted image rendering failed.');
      tinted = [...context.getImageData(15, 15, 1, 1).data];
    }
    instance.dispose();
    instance.dispose();
    return { pending, before, rendered, after, outside, corners, tintReplacement, tinted, releases };
  });
  assert.equal(observed.pending.diagnostic.code, 'resource-pending');
  assert.deepEqual(observed.before, [0, 0, 255, 255]);
  assert.equal(observed.rendered.ok, true);
  assert.deepEqual(observed.after, [0, 255, 0, 255]);
  assert.deepEqual(observed.outside, [0, 0, 0, 0]);
  assert.deepEqual(observed.corners, [[255, 0, 0, 255], [0, 0, 255, 255], [255, 255, 0, 255], [255, 255, 255, 255], [0, 255, 0, 255]]);
  assert.equal(observed.tintReplacement.ok, true);
  for (const [value, expected] of observed.tinted.map((value, index) => [value, [100, 25, 52, 64][index]])) assert.ok(Math.abs(value - expected) <= 3, `${value} differs from ${expected}`);
  assert.equal(observed.releases, 3);
});

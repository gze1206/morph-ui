import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';
import { launchTestBrowser } from './browser-test-support.mjs';

test('GH-46 AC-3 AC-10 shared render fixture reaches Canvas and Phaser pixels', { timeout: 60000 }, async t => {
  const fixture = JSON.parse(await readFile(new URL('../tests/fixtures/backend-render.json', import.meta.url), 'utf8'));
  assert.ok(fixture.length >= 17);
  const files = new Map([
    ['/phaser.js', new URL('./node_modules/phaser/dist/phaser.min.js', import.meta.url)],
    ['/runtimes/phaser/backend.mjs', new URL('../runtimes/phaser/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/backend.mjs', new URL('../runtimes/canvas/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/resources.mjs', new URL('../runtimes/canvas/resources.mjs', import.meta.url)],
    ['/runtimes/canvas/capabilities.mjs', new URL('../runtimes/canvas/capabilities.mjs', import.meta.url)],
    ['/runtimes/threejs/uil-loader.js', new URL('../runtimes/threejs/uil-loader.js', import.meta.url)],
  ]);
  const server = createServer(async (req, res) => {
    if (req.url === '/') { res.writeHead(200, { 'content-type': 'text/html' }); res.end('<!doctype html><div id=game></div>'); return; }
    const file = files.get(req.url);
    if (!file) { res.writeHead(404); res.end(); return; }
    try { res.writeHead(200, { 'content-type': 'text/javascript' }); res.end(await readFile(file)); }
    catch { res.destroy(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const browser = await launchTestBrowser(t, server, () => chromium.launch({ executablePath: process.env.MORPH_CHROMIUM_PATH || undefined }));
  const page = await browser.newPage();
  const pageErrors = []; page.on('pageerror', error => pageErrors.push(error.message));
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  await page.addScriptTag({ url: '/phaser.js' });
  await page.evaluate(() => new Promise((resolve, reject) => {
    const timeout=setTimeout(()=>reject(new Error('Phaser scene timed out')),15000);
    window.game=new Phaser.Game({type:Phaser.CANVAS,width:10,height:10,transparent:true,parent:'game',audio:{noAudio:true},scene:{create(){clearTimeout(timeout);window.scene=this;resolve();}}});
  }));
  const observed = await page.evaluate(async cases => {
    const { createCanvasBackend } = await import('/runtimes/canvas/backend.mjs');
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const results = []; let sequence = 0;
    for (const backend of ['canvas','phaser']) for (const item of cases) {
      const create = (doc, canvas, options) => backend === 'canvas'
        ? createCanvasBackend(doc, { ...options, context: canvas.getContext('2d') })
        : createPhaserBackend(doc, { ...options, scene: window.scene, surface: canvas, textureKey: `fixture-${sequence++}` });
      const displayed = async canvas => {
        if (backend === 'canvas') return canvas;
        await new Promise(resolve => window.game.events.once('postrender', resolve));
        return window.game.canvas;
      };
      const run = async (imageMode, layered = false) => {
        const canvas = document.createElement('canvas'); canvas.width = 10; canvas.height = 10;
        const context = canvas.getContext('2d');
        const style = imageMode ? { image: item.image, imageTint: item.tint, imageSlice: item.slice, background: layered ? item.background : null } : { background: item.background };
        for (const key of Object.keys(style)) if (style[key] === null) delete style[key];
        const doc = { version: 1, name: 'alpha', viewport: { width: 10, height: 10 }, root: { id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 10, height: 10 }, style, children: [] } };
        const created = create(doc, canvas, { images: true, required: [] });
        if (!created.ok) throw new Error(JSON.stringify(created.diagnostic));
        const instance = created.instance;
        if (imageMode) {
          const source = document.createElement('canvas'); source.width = 10; source.height = 10;
          const sourceContext = source.getContext('2d');
          const pixel = sourceContext.createImageData(10, 10);
          for (let i = 0; i < pixel.data.length; i += 4) pixel.data.set(item.sourceRgba, i);
          sourceContext.putImageData(pixel, 0, 0);
          const slot = instance.resourcesFor('root');
          const completed = slot.complete(slot.begin(item.image), { kind: 'success', lease: { resource: source, release() {} } });
          if (completed.kind !== 'applied') throw new Error(JSON.stringify(completed));
        }
        const rendered = instance.render();
        if (!rendered.ok) throw new Error(JSON.stringify(rendered.diagnostic));
        const output = await displayed(canvas);
        const result = [...output.getContext('2d').getImageData(5, 5, 1, 1).data];
        instance.dispose();
        return result;
      };
      const runText = async () => {
        const canvas = document.createElement('canvas'); canvas.width = 10; canvas.height = 10;
        const context = canvas.getContext('2d');
        const style = item.color === null ? {} : { color: item.color };
        const doc = { version: 1, name: 'text', viewport: { width: 10, height: 10 }, root: { id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 10, height: 10 }, children: [
          { id: 'label', kind: 'label', text: 'x', layout: { x: 0, y: 0, width: 10, height: 10 }, style, children: [] },
        ] } };
        const host = { status: () => 'ready', measure: () => ({ width: 10, height: 10 }), draw: (_policy, _text, _size, box, ctx, renderStyle) => { ctx.fillStyle = renderStyle.color; ctx.fillRect(box.x, box.y, box.width, box.height); } };
        const created = create(doc, canvas, { required: [{ name: 'morph.text', version: 1 }], text: { host, fontId: 'example' } });
        if (!created.ok) throw new Error(JSON.stringify(created.diagnostic));
        const rendered = created.instance.render();
        if (!rendered.ok) throw new Error(JSON.stringify(rendered.diagnostic));
        const output = await displayed(canvas);
        const result = [...output.getContext('2d').getImageData(5, 5, 1, 1).data];
        created.instance.dispose();
        return result;
      };
      const runSlicePattern = async () => {
        if (!item.expectedSliceCorners) return null;
        const canvas = document.createElement('canvas'); canvas.width = 10; canvas.height = 10;
        const context = canvas.getContext('2d'); context.imageSmoothingEnabled = false;
        const doc = { version: 1, name: 'slice', viewport: { width: 10, height: 10 }, root: { id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 10, height: 10 }, style: { image: item.image, imageSlice: item.slice }, children: [] } };
        const created = create(doc, canvas, { images: true, required: [] });
        if (!created.ok) throw new Error(JSON.stringify(created.diagnostic));
        const source = document.createElement('canvas'); source.width = 4; source.height = 4;
        const sourceContext = source.getContext('2d'); sourceContext.fillStyle = '#00ff00'; sourceContext.fillRect(0, 0, 4, 4);
        for (const [x, y, color] of [[0, 0, '#ff0000'], [3, 0, '#0000ff'], [0, 3, '#ffff00'], [3, 3, '#ffffff']]) { sourceContext.fillStyle = color; sourceContext.fillRect(x, y, 1, 1); }
        const slot = created.instance.resourcesFor('root');
        const completed = slot.complete(slot.begin(item.image), { kind: 'success', lease: { resource: source, release() {} } });
        if (completed.kind !== 'applied') throw new Error(JSON.stringify(completed));
        const rendered = created.instance.render();
        if (!rendered.ok) throw new Error(JSON.stringify(rendered.diagnostic));
        const output = await displayed(canvas);
        const pixels = [[0, 0], [9, 0], [0, 9], [9, 9], [5, 5]].map(([x, y]) => [...output.getContext('2d').getImageData(x, y, 1, 1).data]);
        created.instance.dispose();
        return pixels;
      };
      results.push({ backend, id: item.id, fill: await run(false), image: item.image === null ? null : await run(true), composite: item.expectedCompositeRgba === null ? null : await run(true, true), text: await runText(), sliceCorners: await runSlicePattern() });
    }
    return results;
  }, fixture);
  assert.equal(observed.filter(item => item.backend === 'phaser').length, fixture.length, 'Phaser must replay every render fixture');
  assert.equal(observed.length, fixture.length * 2);
  for (let i = 0; i < observed.length; i++) {
    const expected = fixture[i % fixture.length]; const actual = observed[i];
    assert.equal(actual.id, expected.id);
    assert.deepEqual(actual.sliceCorners, expected.expectedSliceCorners ?? null, `${actual.id} slice corners`);
    if (expected.background === null) assert.equal(expected.fillAlpha, null, `${actual.id} has no background fill`);
    else assert.ok(Math.abs(actual.fill[3] / 255 - expected.fillAlpha) <= 5 / 255, `${actual.id} background alpha differs`);
    for (const [key, expectedKey] of [['fill', 'expectedFillRgba'], ['image', 'expectedImageRgba'], ['composite', 'expectedCompositeRgba'], ['text', 'expectedTextRgba']]) {
      if (expected[expectedKey] === null) { assert.equal(actual[key], null, `${actual.id} ${key}`); continue; }
      assert.equal(actual[key].length, 4);
      for (let channel = 0; channel < 4; channel++) {
        assert.ok(Math.abs(actual[key][channel] - expected[expectedKey][channel]) <= 5,
          `${actual.id} ${key}[${channel}]: ${actual[key][channel]} != ${expected[expectedKey][channel]}`);
      }
    }
  }
  await page.evaluate(() => window.game.destroy(true));
  assert.deepEqual(pageErrors, []);
});

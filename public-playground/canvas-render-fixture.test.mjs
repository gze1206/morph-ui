import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';

test('GH-46 AC-3 shared render fixture reaches Canvas pixels', async t => {
  const fixture = JSON.parse(await readFile(new URL('../tests/fixtures/backend-render.json', import.meta.url), 'utf8'));
  const files = new Map([
    ['/runtimes/canvas/backend.mjs', new URL('../runtimes/canvas/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/resources.mjs', new URL('../runtimes/canvas/resources.mjs', import.meta.url)],
    ['/runtimes/threejs/uil-loader.js', new URL('../runtimes/threejs/uil-loader.js', import.meta.url)],
  ]);
  const server = createServer(async (req, res) => {
    if (req.url === '/') { res.writeHead(200, { 'content-type': 'text/html' }); res.end('<!doctype html>'); return; }
    const file = files.get(req.url);
    if (!file) { res.writeHead(404); res.end(); return; }
    try { res.writeHead(200, { 'content-type': 'text/javascript' }); res.end(await readFile(file)); }
    catch { res.destroy(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  t.after(() => new Promise(resolve => server.close(resolve)));
  const browser = await chromium.launch({ executablePath: process.env.MORPH_CHROMIUM_PATH || undefined });
  t.after(() => browser.close());
  const page = await browser.newPage();
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  const observed = await page.evaluate(async cases => {
    const { createCanvasBackend } = await import('/runtimes/canvas/backend.mjs');
    const results = [];
    for (const item of cases) {
      const run = imageMode => {
        const canvas = document.createElement('canvas'); canvas.width = 10; canvas.height = 10;
        const context = canvas.getContext('2d');
        const style = imageMode ? { image: item.image, imageTint: item.tint, imageSlice: item.slice } : { background: item.background };
        for (const key of Object.keys(style)) if (style[key] === null) delete style[key];
        const doc = { version: 1, name: 'alpha', viewport: { width: 10, height: 10 }, root: { id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 10, height: 10 }, style, children: [] } };
        const created = createCanvasBackend(doc, { context, images: true, required: [] });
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
        const result = [...context.getImageData(5, 5, 1, 1).data];
        instance.dispose();
        return result;
      };
      results.push({ id: item.id, fill: run(false), image: item.image === null ? null : run(true) });
    }
    return results;
  }, fixture);
  assert.equal(observed.length, fixture.length);
  for (let i = 0; i < fixture.length; i++) {
    const expected = fixture[i]; const actual = observed[i];
    assert.equal(actual.id, expected.id);
    if (expected.background === null) assert.equal(expected.fillAlpha, null, `${actual.id} has no background fill`);
    else assert.ok(Math.abs(actual.fill[3] / 255 - expected.fillAlpha) <= 5 / 255, `${actual.id} background alpha differs`);
    for (const [key, expectedKey] of [['fill', 'expectedFillRgba'], ['image', 'expectedImageRgba']]) {
      if (expected[expectedKey] === null) { assert.equal(actual[key], null, `${actual.id} ${key}`); continue; }
      assert.equal(actual[key].length, 4);
      for (let channel = 0; channel < 4; channel++) {
        assert.ok(Math.abs(actual[key][channel] - expected[expectedKey][channel]) <= 5,
          `${actual.id} ${key}[${channel}]: ${actual[key][channel]} != ${expected[expectedKey][channel]}`);
      }
    }
  }
});

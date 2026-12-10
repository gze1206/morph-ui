import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';
import { launchTestBrowser } from './browser-test-support.mjs';

test('GH-46 AC-10 Canvas and Phaser replay the shared HUD with text and images', async t => {
  const files = new Map([
    ['/phaser.js', new URL('./node_modules/phaser/dist/phaser.min.js', import.meta.url)],
    ['/runtimes/phaser/backend.mjs', new URL('../runtimes/phaser/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/backend.mjs', new URL('../runtimes/canvas/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/resources.mjs', new URL('../runtimes/canvas/resources.mjs', import.meta.url)],
    ['/runtimes/canvas/capabilities.mjs', new URL('../runtimes/canvas/capabilities.mjs', import.meta.url)],
    ['/runtimes/threejs/uil-loader.js', new URL('../runtimes/threejs/uil-loader.js', import.meta.url)],
  ]);
  const server = createServer(async (req, res) => {
    if (req.url === '/') { res.writeHead(200, { 'content-type': 'text/html' }); res.end('<canvas id="canvas" width="1920" height="1080"></canvas><div id="game"></div>'); return; }
    const file = files.get(req.url);
    if (!file) { res.writeHead(404); res.end(); return; }
    try { res.writeHead(200, { 'content-type': 'text/javascript' }); res.end(await readFile(file)); } catch { res.destroy(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const browser = await launchTestBrowser(t, server, () => chromium.launch({ executablePath: process.env.MORPH_CHROMIUM_PATH || undefined }));
  const page = await browser.newPage();
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  await page.addScriptTag({ url: '/phaser.js' });
  const fixture = JSON.parse(await readFile(new URL('../tests/fixtures/uil-v1/hud.json', import.meta.url), 'utf8'));
  const replay = JSON.parse(await readFile(new URL('../tests/fixtures/phase2/replay.json', import.meta.url), 'utf8'));
  const sequence = replay.sequences.find(item => item.id === 'hud-updates');
  assert.ok(sequence);
  await page.evaluate(async doc => {
    const { createCanvasBackend } = await import('/runtimes/canvas/backend.mjs');
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const textHost = (context, log) => ({
      status: () => 'ready',
      measure(policy, value) { context.font = `${policy.fontSize * policy.scale}px sans-serif`; return { width: context.measureText(value).width, height: policy.fontSize * policy.scale }; },
      // The test host deliberately uses top-left alignment for both backends.
      draw(policy, value, size, box, ctx, style) { log.push({ value, box: { ...box } }); ctx.font = `${policy.fontSize * policy.scale}px sans-serif`; ctx.textBaseline = 'top'; ctx.fillStyle = style.color; ctx.fillText(value, box.x, box.y, policy.wrapWidth); },
    });
    const canvas = document.querySelector('#canvas');
    const surface = document.createElement('canvas'); surface.width = 1920; surface.height = 1080;
    window.drawn = [[], []];
    const canvasResult = createCanvasBackend(doc, { context: canvas.getContext('2d'), images: true, text: { host: textHost(canvas.getContext('2d'), window.drawn[0]), fontId: 'sans-serif' }, required: [{ name: 'ext.morph.image', version: 1 }, { name: 'ext.morph.text', version: 1 }] });
    if (!canvasResult.ok) throw new Error(JSON.stringify(canvasResult.diagnostic));
    window.canvasInstance = canvasResult.instance;
    window.game = new Phaser.Game({ type: Phaser.CANVAS, width: 1920, height: 1080, transparent: true, parent: 'game', audio: { noAudio: true }, scene: { create() {
      try {
        const result = createPhaserBackend(doc, { scene: this, surface, textureKey: 'hud-fixture', images: true, text: { host: textHost(surface.getContext('2d'), window.drawn[1]), fontId: 'sans-serif' }, required: [{ name: 'ext.morph.image', version: 1 }, { name: 'ext.morph.text', version: 1 }] });
        if (!result.ok) { window.failure = JSON.stringify(result.diagnostic); return; }
        window.phaserInstance = result.instance;
        window.ready = true;
      } catch (error) { try { window.failure = String(error?.stack ?? error); } catch { window.failure = 'Unprintable error'; } }
    } } });
  }, fixture);
  await page.waitForFunction(() => window.ready || window.failure);
  assert.equal(await page.evaluate(() => window.failure), undefined);
  const observed = await page.evaluate(async ({ doc, steps }) => {
    const instances = [window.canvasInstance, window.phaserInstance];
    const imageNodes = [];
    const visit = node => { if (node.style?.image) imageNodes.push(node); for (const child of node.children) visit(child); };
    visit(doc.root);
    let releases = 0;
    for (const instance of instances) for (const node of imageNodes) {
      const image = document.createElement('canvas'); image.width = 256; image.height = 256;
      const imageCtx = image.getContext('2d'); imageCtx.fillStyle = node.id.endsWith('/nhealth-fill') ? '#00ff00' : '#2468ac'; imageCtx.fillRect(0, 0, 256, 256);
      const slot = instance.resourcesFor(node.id);
      const result = slot.complete(slot.begin(node.style.image), { kind: 'success', lease: { resource: image, release() { releases++; } } });
      if (result.kind !== 'applied') throw new Error(JSON.stringify(result));
    }
    const events = [[], []], texts = [], pixels = [];
    for (const step of steps) {
      if (step.action === 'state') {
        instances.forEach(instance => Object.entries(step.patch).forEach(([key, value]) => instance.setState(key, String(value))));
        window.drawn.forEach(log => { log.length = 0; });
        instances.forEach(instance => { const result = instance.render(); if (!result.ok) throw new Error(JSON.stringify(result.diagnostic)); });
        await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
        texts.push(window.drawn.map(log => [...log]));
        pixels.push([document.querySelector('#canvas'), window.game.canvas].map(canvas => [[30, 30], [250, 80], [350, 80], [1700, 900], [600, 80], [290, 40]].map(([x, y]) => [...canvas.getContext('2d').getImageData(x, y, 1, 1).data])));
      } else if (step.action === 'click') instances.forEach((instance, i) => { const event = instance.clickAt(...step.point); events[i].push(event === null ? [] : [event]); });
    }
    const disposed = instances.map(instance => instance.dispose() === undefined);
    return { events, texts, pixels, disposed, releases, resourceCount: imageNodes.length, textureRemains: window.game.scene.scenes[0].textures.exists('hud-fixture') };
  }, { doc: fixture, steps: sequence.steps });
  const expectedEvents = sequence.steps.filter(step => step.action === 'click').map(step => step.expect.events);
  assert.deepEqual(observed.events, [expectedEvents, expectedEvents]);
  const hp = sequence.steps[0].expect.bindings.find(binding => binding.field === 'text').value;
  for (const pair of observed.texts) {
    assert.deepEqual(pair[0], pair[1]);
    assert.ok(pair[0].some(item => item.value === hp));
  }
  assert.ok(observed.texts[0][0].some(item => item.value === '인벤토리 [I]'));
  assert.ok(!observed.texts[1][0].some(item => item.value === '인벤토리 [I]'));
  for (const pair of observed.pixels) assert.deepEqual(pair[0], pair[1]);
  assert.deepEqual(observed.pixels[0][0][0], [36, 104, 172, 255]);
  assert.deepEqual(observed.pixels[0][0][1], [0, 255, 0, 255]);
  assert.deepEqual(observed.pixels[0][0][2], [36, 104, 172, 255]);
  assert.deepEqual(observed.pixels[1][0][2], [0, 255, 0, 255]);
  assert.deepEqual(observed.pixels[0][0][3], [36, 104, 172, 255]);
  assert.deepEqual(observed.pixels[1][0][3], [0, 0, 0, 0]);
  assert.deepEqual(observed.pixels[1][0][4], [36, 104, 172, 255]);
  assert.deepEqual(observed.pixels[0][0][5], [255, 255, 255, 255]);
  assert.deepEqual(observed.disposed, [true, true]);
  assert.equal(observed.releases, observed.resourceCount * 2);
  assert.equal(observed.textureRemains, false);
});

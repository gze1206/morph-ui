import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';

test('GH-46 AC-10 Phaser WebGL surface renders and releases resources', async t => {
  const files = new Map([
    ['/phaser.js', new URL('./node_modules/phaser/dist/phaser.min.js', import.meta.url)],
    ['/runtimes/phaser/backend.mjs', new URL('../runtimes/phaser/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/backend.mjs', new URL('../runtimes/canvas/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/resources.mjs', new URL('../runtimes/canvas/resources.mjs', import.meta.url)],
    ['/runtimes/canvas/capabilities.mjs', new URL('../runtimes/canvas/capabilities.mjs', import.meta.url)],
    ['/runtimes/threejs/uil-loader.js', new URL('../runtimes/threejs/uil-loader.js', import.meta.url)],
  ]);
  const server = createServer(async (req, res) => {
    if (req.url === '/') { res.writeHead(200, { 'content-type': 'text/html' }); res.end('<link rel="icon" href="data:," /><div id="game"></div>'); return; }
    const file = files.get(req.url);
    if (!file) { res.writeHead(404); res.end(); return; }
    try { res.writeHead(200, { 'content-type': 'text/javascript' }); res.end(await readFile(file)); } catch { res.destroy(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  t.after(() => new Promise(resolve => { server.closeAllConnections(); server.close(resolve); }));
  const browser = await chromium.launch({ executablePath: process.env.MORPH_CHROMIUM_PATH || undefined, args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader'] });
  t.after(() => browser.close());
  const page = await browser.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(`page: ${error.message}`));
  page.on('console', message => { if (message.type() === 'error') errors.push(`console: ${message.text()}`); });
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  await page.addScriptTag({ url: '/phaser.js' });
  await page.evaluate(async () => {
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const surface = document.createElement('canvas'); surface.width = 100; surface.height = 80;
    const doc = { version: 1, name: 'webgl', viewport: { width: 100, height: 80 }, root: {
      id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, style: { background: '#000000' }, children: [
        { id: 'art', kind: 'panel', layout: { x: 10, y: 10, width: 20, height: 20 }, style: { image: 'red', imageTint: '#80ffffff' }, bind: { visible: 'show' }, children: [] },
        { id: 'over', kind: 'panel', layout: { x: 10, y: 10, width: 5, height: 5 }, style: { background: '#00ff00' }, children: [] },
        { id: 'caption', kind: 'label', text: 'A', layout: { x: 40, y: 40, width: 12, height: 12 }, children: [] },
        { id: 'button', kind: 'button', text: '', layout: { x: 60, y: 10, width: 20, height: 20 }, events: { click: 'activate' }, children: [] },
      ],
    } };
    let measured, drawn;
    const host = { status: () => 'ready', measure(policy) { measured = policy; return { width: 4, height: 4 }; }, draw(policy, value, size, box, ctx) { drawn = policy; ctx.fillStyle = '#ffffff'; ctx.fillRect(box.x, box.y, size.width, size.height); } };
    window.releases = 0;
    window.game = new Phaser.Game({ type: Phaser.WEBGL, width: 100, height: 80, transparent: true, parent: 'game', audio: { noAudio: true }, scene: { create() {
      try {
        const result = createPhaserBackend(doc, { scene: this, surface, textureKey: 'webgl-test', text: { host, fontId: 'test' }, images: true, required: [{ name: 'ext.morph.text', version: 1 }, { name: 'ext.morph.image', version: 1 }] });
        if (!result.ok) { window.failure = JSON.stringify(result.diagnostic); return; }
        window.instance = result.instance;
        const source = document.createElement('canvas'); source.width = 2; source.height = 2;
        source.getContext('2d').fillStyle = '#ff0000'; source.getContext('2d').fillRect(0, 0, 2, 2);
        const slot = window.instance.resourcesFor('art');
        const applied = slot.complete(slot.begin('red'), { kind: 'success', lease: { resource: source, release() { window.releases++; } } });
        if (applied.kind !== 'applied') throw new Error(JSON.stringify(applied));
        const rendered = window.instance.render();
        if (!rendered.ok) throw new Error(JSON.stringify(rendered.diagnostic));
        window.samePolicy = measured === drawn;
        window.ready = true;
      } catch (error) { try { window.failure = String(error?.stack ?? error); } catch { window.failure = 'Unprintable error'; } }
    } } });
  });
  await page.waitForFunction(() => window.ready || window.failure, null, { timeout: 15000 });
  assert.equal(await page.evaluate(() => window.failure), undefined);
  const result = await page.evaluate(async () => {
    const pixel = (x, y) => new Promise(resolve => window.game.renderer.snapshotPixel(x, y, color => resolve([color.red, color.green, color.blue, color.alpha])));
    const rendererType = window.game.renderer.type;
    const before = [await pixel(12, 12), await pixel(20, 20), await pixel(41, 41)];
    const click = window.instance.clickAt(65, 15);
    const activated = window.instance.keyDown('Enter');
    window.instance.setState('show', 'false');
    const render = window.instance.render();
    const after = await pixel(20, 20);
    const scene = window.game.scene.scenes[0];
    const display = window.instance.display;
    const source = scene.textures.get('webgl-test').source[0];
    const wrapper = source.glTexture;
    const gl = window.game.renderer.gl;
    const handle = wrapper.webGLTexture;
    const beforeCleanup = { displayed: scene.children.list.includes(display), texture: gl.isTexture(handle) };
    const disposal = window.instance.dispose();
    const afterCleanup = { displayed: scene.children.list.includes(display), texture: gl.isTexture(handle), sourceTexture: source.glTexture, wrapperTexture: wrapper.webGLTexture };
    return { rendererType, expectedRenderer: Phaser.WEBGL, before, after, click, activated, render, disposal, beforeCleanup, afterCleanup, samePolicy: window.samePolicy, releases: window.releases, textureRemains: scene.textures.exists('webgl-test') };
  });
  assert.equal(result.rendererType, result.expectedRenderer);
  assert.deepEqual(result.before, [[0, 255, 0, 255], [128, 0, 0, 255], [255, 255, 255, 255]]);
  assert.deepEqual(result.after, [0, 0, 0, 255]);
  assert.deepEqual(result.click, { id: 'button', event: 'activate' });
  assert.deepEqual(result.activated, { ok: true, event: result.click });
  assert.equal(result.render.ok, true);
  assert.equal(result.disposal, undefined);
  assert.equal(result.samePolicy, true);
  assert.equal(result.releases, 1);
  assert.equal(result.textureRemains, false);
  assert.deepEqual(result.beforeCleanup, { displayed: true, texture: true });
  assert.deepEqual(result.afterCleanup, { displayed: false, texture: false, sourceTexture: null, wrapperTexture: null });
  assert.deepEqual(errors, []);
});

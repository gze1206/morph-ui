import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';
import { launchTestBrowser } from './browser-test-support.mjs';

test('GH-46 AC-10 Phaser surface displays text in document order', async t => {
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
  const browser = await launchTestBrowser(t, server, () => chromium.launch({ executablePath: process.env.MORPH_CHROMIUM_PATH || undefined }));
  const page = await browser.newPage();
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  await page.addScriptTag({ url: '/phaser.js' });
  await page.evaluate(async () => {
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const surface = document.createElement('canvas'); surface.width = 100; surface.height = 80;
    const context = surface.getContext('2d');
    let measured, drawn;
    const host = {
      status() { return document.fonts.check('20px sans-serif') ? 'ready' : 'pending'; },
      measure(policy, text) { measured = policy; context.font = `${policy.fontSize * policy.scale}px sans-serif`; return { width: Math.min(context.measureText(text).width, policy.wrapWidth), height: policy.fontSize * policy.scale }; },
      draw(policy, text, size, box, ctx, style) { drawn = policy; ctx.font = `${policy.fontSize * policy.scale}px sans-serif`; ctx.fillStyle = style.color; ctx.textBaseline = 'top'; ctx.fillText(text, box.x, box.y, policy.wrapWidth); },
    };
    const doc = { version: 1, name: 'text', viewport: { width: 100, height: 80 }, root: {
      id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, style: { background: '#000000' }, children: [
        { id: 'caption', kind: 'icon', icon: 'WWWW', layout: { x: 10, y: 10, width: 50, height: 25 }, style: { fontSize: 20, color: '#ffffff' }, children: [] },
        { id: 'overlay', kind: 'panel', layout: { x: 10, y: 10, width: 20, height: 25 }, style: { background: '#00ff00' }, children: [] },
        { id: 'label', kind: 'label', text: 'W', layout: { x: 65, y: 10, width: 30, height: 25 }, style: { fontSize: 20, color: '#ffffff' }, children: [] },
      ],
    } };
    window.game = new Phaser.Game({ type: Phaser.CANVAS, width: 100, height: 80, transparent: true, parent: 'game', audio: { noAudio: true }, scene: { create() {
      const result = createPhaserBackend(doc, { scene: this, surface, textureKey: 'morph-text-test', text: { host, fontId: 'sans-serif' }, required: [{ name: 'morph.text', version: 1 }] });
      if (!result.ok) { window.failure = JSON.stringify(result.diagnostic); return; }
      window.instance = result.instance;
      const rendered = result.instance.render();
      if (!rendered.ok) { window.failure = JSON.stringify(rendered.diagnostic); return; }
      window.samePolicy = measured === drawn;
      window.ready = true;
    } } });
  });
  await page.waitForFunction(() => window.ready || window.failure);
  assert.equal(await page.evaluate(() => window.failure), undefined);
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  const observed = await page.evaluate(() => {
    const pixels = window.game.canvas.getContext('2d').getImageData(0, 0, 100, 80).data;
    let leftWhite = 0, rightWhite = 0, labelWhite = 0;
    for (let y = 10; y < 35; y++) for (let x = 10; x < 60; x++) {
      const i = (y * 100 + x) * 4;
      if (pixels[i] > 220 && pixels[i + 1] > 220 && pixels[i + 2] > 220) { if (x < 30) leftWhite++; else rightWhite++; }
    }
    for (let y = 10; y < 35; y++) for (let x = 65; x < 95; x++) {
      const i = (y * 100 + x) * 4;
      if (pixels[i] > 220 && pixels[i + 1] > 220 && pixels[i + 2] > 220) labelWhite++;
    }
    const samePolicy = window.samePolicy;
    const scene = window.game.scene.scenes[0];
    window.instance.dispose();
    return { samePolicy, leftWhite, rightWhite, labelWhite, textureRemains: scene.textures.exists('morph-text-test') };
  });
  assert.equal(observed.samePolicy, true);
  assert.equal(observed.leftWhite, 0);
  assert.ok(observed.rightWhite > 0);
  assert.ok(observed.labelWhite > 0);
  assert.equal(observed.textureRemains, false);

  // GH-46 AC-5: replay the same width bounds on the Phaser surface path.
  const fixture = JSON.parse(await readFile(new URL('../tests/fixtures/backend-text-width.json', import.meta.url), 'utf8'));
  const widths = await page.evaluate(async fixture => {
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const scene = window.game.scene.scenes[0];
    return fixture.cases.map(item => {
      const surface = document.createElement('canvas'); surface.width = 100; surface.height = 80;
      const context = surface.getContext('2d');
      let measured, drawn, size;
      const host = {
        status() { return 'ready'; },
        measure(policy, text) { measured = policy; return { width: Math.min(text.length * policy.scale, policy.wrapWidth), height: 10 }; },
        draw(policy, text, measuredSize, box, ctx) { drawn = policy; size = measuredSize; ctx.fillStyle = '#ff0000'; ctx.fillRect(box.x, box.y, measuredSize.width, 10); },
      };
      const doc = { version: 1, name: 'width', viewport: { width: 100, height: 80 }, root: {
        id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, children: [
          { id: 'text', kind: 'label', text: fixture.text, layout: { x: 5, y: 5, width: item.wrapWidth, height: 20 }, children: [] },
        ],
      } };
      const created = createPhaserBackend(doc, { scene, surface, textureKey: `width-${item.id}`, required: [{ name: 'morph.text', version: 1 }], text: { host, fontId: 'test', scale: fixture.scale } });
      if (!created.ok) throw new Error(JSON.stringify(created.diagnostic));
      const rendered = created.instance.render();
      if (!rendered.ok) throw new Error(JSON.stringify(rendered.diagnostic));
      const pixels = context.getImageData(0, 0, 100, 80).data;
      let visible = 0;
      for (let i = 3; i < pixels.length; i += 4) if (pixels[i]) visible++;
      let sessionWidth = -1;
      const sessionHost = {
        status(id) { return id === 'bad' ? { status: 'failed', cause: 'missing' } : 'ready'; },
        measure(policy, text) { return { width: Math.min(text.length * policy.scale, policy.wrapWidth), height: 10 }; },
        draw(policy, text, size) { sessionWidth = size.width; },
      };
      const session = created.instance.createTextSession(sessionHost, { fontId: 'test', scale: fixture.scale, wrapWidth: item.wrapWidth });
      const token = session.tryPrepare(fixture.text).token;
      const sessionDraw = session.tryDraw(token).ok;
      let foreignRejected = false;
      try { session.tryDraw({}); } catch (error) { foreignRejected = error instanceof TypeError && /token/i.test(error.message); }
      const fallback = created.instance.createTextSession(sessionHost, { fontId: 'bad', scale: 1, wrapWidth: 10 }, 'test').tryPrepare('x');
      const replaced = created.instance.replace(doc).ok;
      let staleRejected = false;
      try { session.tryDraw(token); } catch (error) { staleRejected = error instanceof Error && /previous|generation/i.test(error.message); }
      created.instance.dispose();
      return { id: item.id, measuredWidth: measured.wrapWidth, drawnWidth: drawn.wrapWidth, size: size.width, visible, sessionWidth, sessionDraw, foreignRejected, fallback: fallback.diagnostic?.code, replaced, staleRejected };
    });
  }, fixture);
  for (const [index, item] of fixture.cases.entries()) {
    assert.equal(widths[index].id, item.id);
    assert.equal(widths[index].measuredWidth, item.wrapWidth);
    assert.equal(widths[index].drawnWidth, item.wrapWidth);
    assert.equal(widths[index].size, item.expectedWidth);
    assert.equal(widths[index].sessionWidth, item.expectedWidth);
    assert.equal(widths[index].sessionDraw, true);
    assert.equal(widths[index].foreignRejected, true);
    assert.equal(widths[index].fallback, 'diagnostic-required');
    assert.equal(widths[index].replaced, true);
    assert.equal(widths[index].staleRejected, true);
    assert.equal(widths[index].visible > 0, item.expectedWidth > 0);
  }

  const rollback = await page.evaluate(async () => {
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const scene = window.game.scene.scenes[0];
    const doc = { version: 1, name: 'rollback', viewport: { width: 10, height: 10 }, root: { id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 10, height: 10 }, children: [] } };
    const surface = document.createElement('canvas'); surface.width = 10; surface.height = 10;
    scene.textures.once('addtexture', () => { throw null; });
    const textureFailure = createPhaserBackend(doc, { scene, surface, textureKey: 'rollback-texture' });
    const textureRemains = scene.textures.exists('rollback-texture');
    const before = scene.children.list.length;
    scene.events.once('addedtoscene', () => { throw null; });
    const imageFailure = createPhaserBackend(doc, { scene, surface, textureKey: 'rollback-image' });
    return { textureFailure, textureRemains, imageFailure, imageRemains: scene.children.list.length !== before, imageTextureRemains: scene.textures.exists('rollback-image') };
  });
  assert.equal(rollback.textureFailure.diagnostic.code, 'invalid-host');
  assert.deepEqual([rollback.textureRemains, rollback.imageRemains, rollback.imageTextureRemains], [false, false, false]);
  assert.equal(rollback.imageFailure.diagnostic.code, 'invalid-host');

  const imageResult = await page.evaluate(async () => {
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const scene = window.game.scene.scenes[0];
    const surface = document.createElement('canvas'); surface.width = 100; surface.height = 80;
    surface.getContext('2d').imageSmoothingEnabled = false;
    const doc = { version: 1, name: 'image', viewport: { width: 100, height: 80 }, root: { id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, children: [
      { id: 'art', kind: 'icon', icon: 'fallback', layout: { x: 10, y: 10, width: 30, height: 20 }, style: { image: 'sprite', imageSlice: [1, 1, 1, 1], imageTint: '#8080ffff' }, children: [] },
    ] } };
    const created = createPhaserBackend(doc, { scene, surface, textureKey: 'image-test', images: true, required: [{ name: 'ext.morph.image', version: 1 }] });
    if (!created.ok) return { creation: created };
    const instance = created.instance;
    const pending = instance.render();
    const source = document.createElement('canvas'); source.width = 4; source.height = 4;
    const ctx = source.getContext('2d'); ctx.fillStyle = '#00ff00'; ctx.fillRect(0, 0, 4, 4);
    ctx.fillStyle = '#ff0000'; ctx.fillRect(0, 0, 1, 1);
    let releases = 0;
    const slot = instance.resourcesFor('art');
    slot.complete(slot.begin('sprite'), { kind: 'success', lease: { resource: source, release() { releases++; } } });
    const rendered = instance.render();
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    const pixels = window.game.canvas.getContext('2d');
    const corner = [...pixels.getImageData(10, 10, 1, 1).data];
    const center = [...pixels.getImageData(25, 20, 1, 1).data];
    const disposal = instance.dispose();
    return { pending, rendered, corner, center, releases, disposal, textureRemains: scene.textures.exists('image-test') };
  });
  assert.equal(imageResult.creation, undefined, JSON.stringify(imageResult.creation));
  assert.equal(imageResult.pending.diagnostic.code, 'resource-pending');
  assert.equal(imageResult.rendered.ok, true);
  assert.deepEqual(imageResult.corner, [128, 0, 0, 255]);
  assert.deepEqual(imageResult.center, [0, 128, 0, 255]);
  assert.equal(imageResult.releases, 1);
  assert.equal(imageResult.disposal, undefined);
  assert.equal(imageResult.textureRemains, false);
});

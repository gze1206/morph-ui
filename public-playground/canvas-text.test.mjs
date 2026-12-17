import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';
import { launchTestBrowser } from './browser-test-support.mjs';

async function waitForFontRequest(requested, timeoutMs = 3000) {
  let timer;
  try {
    await Promise.race([requested, new Promise((_, reject) => {
      timer = setTimeout(() => reject(new Error('Font request timed out')), timeoutMs);
    })]);
  } finally { clearTimeout(timer); }
}

async function withDelayedFont(t, server, releaseFont, launch, action) {
  t.after(releaseFont);
  const browser = await launchTestBrowser(t, server, launch);
  try { return await action(browser); }
  finally { releaseFont(); }
}

test('GH-46 AC-10 Canvas text host measures and draws with the same browser font', async t => {
  const files = new Map([
    ['/runtimes/canvas/browser-text-host.mjs', new URL('../runtimes/canvas/browser-text-host.mjs', import.meta.url)],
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
    const { createBrowserTextHost } = await import('/runtimes/canvas/browser-text-host.mjs');
    const canvas = document.querySelector('canvas');
    const context = canvas.getContext('2d');
    const doc = { version: 1, name: 'text', viewport: { width: 100, height: 80 }, root: {
      id: 'root', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 80 }, children: [
        { id: 'caption', kind: 'label', text: 'Hello world', layout: { x: 5, y: 5, width: 40, height: 20 }, style: { color: '#ff0000', fontSize: 12 }, children: [] },
      ],
    } };
    let measuredPolicy, drawnPolicy;
    await document.fonts.ready;
    const reference = createBrowserTextHost(context);
    await reference.prepare('sans-serif', 'Hello world', {fontSize:12, scale:1});
    const host = {
      status: reference.status,
      measure(policy, text) { measuredPolicy = policy; return reference.measure(policy, text); },
      draw(policy, text, size, box, ctx, style) { drawnPolicy = policy; reference.draw(policy, text, size, box, ctx, style); },
    };
    const created = createCanvasBackend(doc, { context, required: [{ name: 'morph.text', version: 1 }], text: { host, fontId: 'sans-serif' } });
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

  // GH-46 AC-5: replay the same width bounds as the .NET conformance host.
  const fixture = JSON.parse(await readFile(new URL('../tests/fixtures/backend-text-width.json', import.meta.url), 'utf8'));
  const widths = await page.evaluate(async fixture => {
    const { createCanvasBackend } = await import('/runtimes/canvas/backend.mjs');
    return fixture.cases.map(item => {
      const canvas = document.createElement('canvas'); canvas.width = 100; canvas.height = 80;
      const context = canvas.getContext('2d');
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
      const created = createCanvasBackend(doc, { context, required: [{ name: 'morph.text', version: 1 }], text: { host, fontId: 'test', scale: fixture.scale } });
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
});

test('GH-157 AC-1 waits for a delayed unicode-range Korean font', async t => {
  let releaseFont;
  const gate = new Promise(resolve => { releaseFont = resolve; });
  let requested = false, signalRequest;
  const requestedPromise = new Promise(resolve => { signalRequest = resolve; });
  const files = new Map([
    ['/runtimes/canvas/browser-text-host.mjs', new URL('../runtimes/canvas/browser-text-host.mjs', import.meta.url)],
    ['/runtimes/canvas/backend.mjs', new URL('../runtimes/canvas/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/resources.mjs', new URL('../runtimes/canvas/resources.mjs', import.meta.url)],
    ['/runtimes/canvas/capabilities.mjs', new URL('../runtimes/canvas/capabilities.mjs', import.meta.url)],
    ['/runtimes/threejs/uil-loader.js', new URL('../runtimes/threejs/uil-loader.js', import.meta.url)],
  ]);
  const server = createServer(async (req, res) => {
    if (req.url === '/') { res.writeHead(200, {'content-type':'text/html'}).end('<canvas width="100" height="80"></canvas>'); return; }
    if (req.url === '/korean.ttf') {
      requested = true; signalRequest(); await gate;
      try { res.writeHead(200, {'content-type':'font/ttf'}).end(await readFile(new URL('../games/assets/fonts/Galmuri11-Bold.ttf', import.meta.url))); } catch { res.destroy(); }
      return;
    }
    const file = files.get(req.url);
    if (!file) { res.writeHead(404).end(); return; }
    res.writeHead(200, {'content-type':'text/javascript'}).end(await readFile(file));
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  await withDelayedFont(t, server, releaseFont, () => chromium.launch({executablePath:process.env.MORPH_CHROMIUM_PATH || undefined}), async browser => {
    const page = await browser.newPage();
    await page.goto(`http://127.0.0.1:${server.address().port}/`);
    const initial = await page.evaluate(async () => {
      const {createCanvasBackend} = await import('/runtimes/canvas/backend.mjs');
      const {createBrowserTextHost} = await import('/runtimes/canvas/browser-text-host.mjs');
      document.fonts.add(new FontFace('DelayedKorean', 'url(/korean.ttf)', {unicodeRange:'U+AC00-D7A3'}));
      const context = document.querySelector('canvas').getContext('2d');
      const doc = {version:1,name:'korean',viewport:{width:100,height:80},root:{id:'root',kind:'panel',layout:{x:0,y:0,width:100,height:80},children:[{id:'label',kind:'label',text:'한글',layout:{x:0,y:0,width:80,height:30},style:{fontSize:12,color:'#ffffff'},children:[]}]}};
      const created = createCanvasBackend(doc,{context,text:{host:createBrowserTextHost(context),fontId:'DelayedKorean'}});
      if (!created.ok) throw new Error(JSON.stringify(created.diagnostic));
      window.koreanUi = created.instance;
      return window.koreanUi.render();
    });
    assert.equal(initial.diagnostic?.code, 'font-pending');
    await waitForFontRequest(requestedPromise);
    assert.equal(requested, true);
    releaseFont();
    await page.waitForFunction(() => window.koreanUi.render().ok);
    assert.equal(await page.evaluate(() => document.fonts.check('12px DelayedKorean', '한글')), true);
  });
});

test('GH-157 AC-1 font request timeout closes browser and server', async () => {
  let release, requested;
  let released = false;
  const gate = new Promise(resolve => { release = () => { released = true; resolve(); }; });
  const gotRequest = new Promise(resolve => { requested = resolve; });
  const server = createServer(async (req, res) => {
    if (req.url === '/font') { requested(); await gate; res.end(); }
    else res.end('ok');
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const hooks = [];
  const testContext = {after(callback) { hooks.push(callback); }};
  let browser;
  try {
    await assert.rejects(withDelayedFont(testContext, server, release, async () => {
      browser = await chromium.launch({executablePath:process.env.MORPH_CHROMIUM_PATH || undefined});
      return browser;
    }, async browser => {
      const page = await browser.newPage();
      await page.goto(`http://127.0.0.1:${server.address().port}/`);
      await page.evaluate(() => { fetch('/font').catch(() => {}); });
      await waitForFontRequest(gotRequest);
      await waitForFontRequest(new Promise(() => {}), 50);
    }), /Font request timed out/);
  } finally {
    for (const hook of hooks) await hook();
  }
  assert.equal(released, true);
  assert.equal(browser.isConnected(), false);
  assert.equal(server.listening, false);
});

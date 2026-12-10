import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';
import { launchTestBrowser } from './browser-test-support.mjs';

test('GH-46 AC-10 Canvas and Phaser replay shared nested fixture in a browser', async t => {
  const files = new Map([
    ['/phaser.js', new URL('./node_modules/phaser/dist/phaser.min.js', import.meta.url)],
    ['/runtimes/phaser/backend.mjs', new URL('../runtimes/phaser/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/backend.mjs', new URL('../runtimes/canvas/backend.mjs', import.meta.url)],
    ['/runtimes/canvas/resources.mjs', new URL('../runtimes/canvas/resources.mjs', import.meta.url)],
    ['/runtimes/canvas/capabilities.mjs', new URL('../runtimes/canvas/capabilities.mjs', import.meta.url)],
    ['/runtimes/threejs/uil-loader.js', new URL('../runtimes/threejs/uil-loader.js', import.meta.url)],
  ]);
  const server = createServer(async (req, res) => {
    if (req.url === '/') { res.writeHead(200, { 'content-type': 'text/html' }); res.end('<canvas id="canvas" width="64" height="48"></canvas><div id="game"></div>'); return; }
    const file = files.get(req.url);
    if (!file) { res.writeHead(404); res.end(); return; }
    try { res.writeHead(200, { 'content-type': 'text/javascript' }); res.end(await readFile(file)); } catch { res.destroy(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const browser = await launchTestBrowser(t, server, () => chromium.launch({ executablePath: process.env.MORPH_CHROMIUM_PATH || undefined }));
  const page = await browser.newPage();
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  await page.addScriptTag({ url: '/phaser.js' });
  const fixture = JSON.parse(await readFile(new URL('../tests/fixtures/phase2/wrappers.json', import.meta.url), 'utf8'));
  const capabilities = JSON.parse(await readFile(new URL('../tests/fixtures/backend-capabilities.json', import.meta.url), 'utf8')).filter(item => item.scope === 'runtime');
  const documentCases = JSON.parse(await readFile(new URL('../tests/fixtures/uil-v1/cases.json', import.meta.url), 'utf8'));
  const replay = JSON.parse(await readFile(new URL('../tests/fixtures/phase2/replay.json', import.meta.url), 'utf8'));
  const replacement = JSON.parse(await readFile(new URL('../tests/fixtures/uil-v1/replacement.json', import.meta.url), 'utf8'));
  const sequence = replay.sequences.find(item => item.id === 'nested-wrappers');
  assert.ok(sequence);
  await page.evaluate(async doc => {
    const { createCanvasBackend } = await import('/runtimes/canvas/backend.mjs');
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const canvas = createCanvasBackend(doc, { context: document.querySelector('#canvas').getContext('2d') });
    if (!canvas.ok) throw new Error(JSON.stringify(canvas.diagnostic));
    window.canvasInstance = canvas.instance;
    window.game = new Phaser.Game({ type: Phaser.CANVAS, width: 64, height: 48, transparent: true, parent: 'game', audio: { noAudio: true }, scene: { create() {
      try {
        const phaser = createPhaserBackend(doc, { scene: this });
        if (!phaser.ok) { window.failure = JSON.stringify(phaser.diagnostic); return; }
        window.phaserInstance = phaser.instance;
        window.ready = true;
      } catch (error) { try { window.failure = String(error?.stack ?? error); } catch { window.failure = 'Unprintable error'; } }
    } } });
  }, fixture);
  await page.waitForFunction(() => window.ready || window.failure);
  assert.equal(await page.evaluate(() => window.failure), undefined);
  const results = await page.evaluate(async ({ steps, unsupported }) => {
    const instances = [window.canvasInstance, window.phaserInstance];
    for (const instance of instances) { const result = instance.render(); if (!result.ok) throw new Error(JSON.stringify(result.diagnostic)); }
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    const points = [[8, 13], [16, 16], [34, 16], [40, 40], [32, 16]];
    const sample = () => [document.querySelector('#canvas'), window.game.canvas].map(canvas => {
      const ctx = canvas.getContext('2d');
      return points.map(([x, y]) => [...ctx.getImageData(x, y, 1, 1).data]);
    });
    const pixels = sample();
    const events = [[], []], focus = [];
    for (const step of steps) {
      if (step.action === 'click') instances.forEach((instance, i) => events[i].push(instance.clickAt(...step.point)));
      else if (step.action === 'state') instances.forEach(instance => Object.entries(step.patch).forEach(([key, value]) => instance.setState(key, String(value))));
      else if (step.action === 'focus') instances.forEach(instance => focus.push(instance.keyDown('Enter').event));
    }
    const rejected = instances.map(instance => {
      const result = instance.replace(unsupported);
      return { result, document: instance.document.name, state: instance.getState('open') };
    });
    for (const instance of instances) { const result = instance.render(); if (!result.ok) throw new Error(JSON.stringify(result.diagnostic)); }
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    const hiddenPixels = sample();
    instances.forEach(instance => instance.dispose());
    return { pixels, events, focus, rejected, hiddenPixels };
  }, { steps: sequence.steps, unsupported: replacement.after });
  results.capabilities = await page.evaluate(async cases => {
    const { createCanvasBackend } = await import('/runtimes/canvas/backend.mjs');
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const scene=window.game.scene.scenes[0], observed=[];
    for (const [index,item] of cases.entries()) {
      const doc=item.documentInvalid ? null : {version:1,name:'capability',viewport:{width:64,height:48},root:{id:'root',kind:'panel',layout:{x:0,y:0,width:64,height:48},children:[]}};
      for (const path of ['canvas','phaser-graphics','phaser-surface']) {
        const surface=document.createElement('canvas'); surface.width=64; surface.height=48;
        const unavailable=item.renderAvailable===false;
        const context=unavailable ? {} : surface.getContext('2d');
        const renderSurface=unavailable ? {width:64,height:48,getContext:()=>context} : surface;
        const graphicsScene=unavailable ? {add:{graphics:()=>({destroy(){}})}} : scene;
        const result=path==='canvas' ? createCanvasBackend(doc,{context,required:item.required})
          : path==='phaser-graphics' ? createPhaserBackend(doc,{scene:graphicsScene,required:item.required})
          : createPhaserBackend(doc,{scene,surface:renderSurface,textureKey:`cap-${index}`,required:item.required});
        observed.push({id:item.id,path,ok:result.ok,diagnostic:result.diagnostic ?? null});
        if (result.ok) result.instance.dispose();
      }
    }
    return observed;
  }, capabilities);
  assert.equal(results.capabilities?.length, capabilities.length * 3, 'browser must replay every runtime capability fixture on three paths');
  for (const [index,item] of capabilities.entries()) for (let path=0;path<3;path++) {
    const actual=results.capabilities[index*3+path];
    assert.equal(actual.id,item.id); assert.equal(actual.ok,item.expected==='ok',`${actual.path}: ${item.id}`);
    if (!actual.ok) {
      assert.equal(actual.diagnostic.code,item.expected,`${actual.path}: ${item.id}`);
      assert.equal(actual.diagnostic.severity,item.severity); assert.equal(actual.diagnostic.field,item.field);
      if ('cause' in item) assert.equal(actual.diagnostic.cause,item.cause);
    }
  }
  assert.equal(results.documents?.length, documentCases.length * 2, 'both browser paths must classify every UIL case');
  const expected = sequence.steps.filter(step => step.action === 'click').map(step => step.expect.events[0] ?? null);
  assert.deepEqual(results.events, [expected, expected]);
  const focusIndex = sequence.steps.findIndex(step => step.action === 'focus');
  const focusClick = sequence.steps.slice(0, focusIndex).filter(step => step.action === 'click').at(-1);
  const expectedFocus = focusClick?.expect.events[0] ?? null;
  assert.deepEqual(results.focus, [expectedFocus, expectedFocus]);
  for (const rejected of results.rejected) {
    assert.equal(rejected.result.ok, false);
    assert.equal(rejected.result.diagnostic.code, 'unsupported-feature');
    assert.equal(rejected.result.diagnostic.nodeId, 'caption');
    assert.equal(rejected.result.diagnostic.field, 'bind.text');
    assert.equal(rejected.document, fixture.name);
    assert.equal(rejected.state, 'false');
  }
  assert.deepEqual(results.pixels[0][0], [255, 0, 0, 255]);
  assert.deepEqual(results.pixels[0][1], [127, 0, 128, 255]);
  assert.deepEqual(results.pixels[0][2], [0, 0, 0, 0]);
  assert.deepEqual(results.pixels[0][3], [0, 0, 0, 0]);
  assert.deepEqual(results.pixels[0][4], [0, 0, 255, 128]);
  for (const pixels of results.hiddenPixels) for (const pixel of pixels) assert.deepEqual(pixel, [0, 0, 0, 0]);
  for (let point = 0; point < results.pixels[0].length; point++) for (let channel = 0; channel < 4; channel++) {
    assert.ok(Math.abs(results.pixels[0][point][channel] - results.pixels[1][point][channel]) <= 2, `pixel ${point}, channel ${channel}: ${results.pixels[0][point]} vs ${results.pixels[1][point]}`);
  }
});

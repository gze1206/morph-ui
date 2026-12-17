import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';
import { launchTestBrowser } from './browser-test-support.mjs';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { join } from 'node:path';

const root = fileURLToPath(new URL('../', import.meta.url));

test('GH-157 AC-7 Babylon overlay maps input and preserves game input after resize', async t => {
  execFileSync(process.execPath, ['tools/build-babylon-hud.mjs'], {cwd:root});
  const server = createServer(async (req, res) => {
    try { const path = req.url === '/' ? 'index.html' : req.url.slice(1); if (!['index.html','main.mjs'].includes(path)) { res.writeHead(404).end(); return; } res.setHeader('content-type', path.endsWith('.mjs') ? 'text/javascript' : 'text/html'); res.end(await readFile(join(root, 'out/babylon-hud', path))); } catch { res.writeHead(500).end(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const browser = await launchTestBrowser(t, server, () => chromium.launch({executablePath:process.env.MORPH_CHROMIUM_PATH || undefined, args:['--use-gl=angle','--use-angle=swiftshader']}));
  const page = await browser.newPage({viewport:{width:640,height:360}, deviceScaleFactor:2});
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  await page.waitForFunction(() => window.example);
  await page.evaluate(() => { window.gameEvents=0; document.querySelector('#game').addEventListener('pointerdown', () => window.gameEvents++); });
  const click = async (x,y) => { const r=await page.locator('#overlay').boundingBox(); await page.mouse.click(r.x+x*r.width/320,r.y+y*r.height/180); };
  await click(275,15);
  assert.equal(await page.evaluate(() => window.example.ui.getState('paused')), 'true');
  assert.equal(await page.evaluate(() => window.gameEvents), 0);
  await page.setViewportSize({width:500,height:500});
  await click(160,100);
  assert.equal(await page.evaluate(() => window.example.ui.getState('paused')), 'false');
  await click(150,150);
  assert.equal(await page.evaluate(() => window.gameEvents), 1);
  const cdp = await page.context().newCDPSession(page);
  await cdp.send('Emulation.setDeviceMetricsOverride', {width:500, height:500, deviceScaleFactor:1, mobile:false});
  await page.evaluate(() => window.example.resize());
  assert.equal(await page.locator('#overlay').evaluate(canvas => canvas.width), 320);
  await click(275,15);
  assert.equal(await page.evaluate(() => window.example.ui.getState('paused')), 'true');
  assert.equal(await page.evaluate(() => window.gameEvents), 1);
});

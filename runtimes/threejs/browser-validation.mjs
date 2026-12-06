import {createServer} from 'node:http';
import {open, readFile, unlink} from 'node:fs/promises';
import {fileURLToPath, pathToFileURL} from 'node:url';
import {resolve, sep, extname} from 'node:path';

const [browserPath, playwrightPath, outputPrefix] = process.argv.slice(2);
if (!browserPath || !playwrightPath || !outputPrefix) {
  throw new Error('Usage: node browser-validation.mjs <browser executable> <playwright-core index.mjs> <output prefix>');
}
const {chromium} = await import(pathToFileURL(resolve(playwrightPath)));
const root = resolve(fileURLToPath(new URL('../../', import.meta.url)));
const mime = {'.html':'text/html', '.js':'text/javascript', '.json':'application/json', '.png':'image/png'};
const server = createServer(async (request, response) => {
  const pathname = new URL(request.url, 'http://localhost').pathname;
  const path = resolve(root, `.${pathname}`);
  if (!path.startsWith(root + sep)) return response.writeHead(403).end();
  try {
    const data = await readFile(path);
    response.writeHead(200, {'Content-Type': mime[extname(path)] ?? 'application/octet-stream'}).end(data);
  } catch { response.writeHead(404).end(); }
});
await new Promise((resolve, reject) => server.listen(0, '127.0.0.1', resolve).once('error', reject));
let browser;
try {
  browser = await chromium.launch({executablePath: browserPath, headless: true, args: ['--use-angle=d3d11']});
  const page = await browser.newPage({deviceScaleFactor: 1});
  await page.exposeFunction('pressBrowserTab', () => page.keyboard.press('Tab'));
  await page.goto(`http://127.0.0.1:${server.address().port}/runtimes/threejs/renderer.browser-test.html`);
  await page.locator('#results[data-status]').waitFor({timeout: 120000});
  const results = await page.locator('#results').innerText();
  const status = await page.locator('#results').getAttribute('data-status');
  const environment = await page.evaluate(() => {
    const gl = document.createElement('canvas').getContext('webgl2');
    const debug = gl?.getExtension('WEBGL_debug_renderer_info');
    return {userAgent: navigator.userAgent, vendor: debug ? gl.getParameter(debug.UNMASKED_VENDOR_WEBGL) : null,
      renderer: debug ? gl.getParameter(debug.UNMASKED_RENDERER_WEBGL) : null, version: gl?.getParameter(gl.VERSION)};
  });
  const screenshot = await page.screenshot({fullPage: true});
  const pngPath = `${outputPrefix}.png`;
  const png = await open(pngPath, 'wx');
  let json;
  try {
    json = await open(`${outputPrefix}.json`, 'wx');
  } catch (error) {
    await png.close();
    await unlink(pngPath);
    throw error;
  }
  try {
    await png.writeFile(screenshot);
    await json.writeFile(JSON.stringify({browser: browser.version(), environment, status, results}, null, 2) + '\n');
  } finally {
    await png.close();
    await json.close();
  }
  console.log(results);
  if (status !== 'passed') process.exitCode = 1;
} finally {
  await browser?.close();
  server.close();
}

import {createServer} from 'node:http';
import {readFile, writeFile} from 'node:fs/promises';
import {fileURLToPath, pathToFileURL} from 'node:url';
import {resolve, sep, extname} from 'node:path';

const [browserPath, playwrightPath, output] = process.argv.slice(2);
if (!browserPath || !playwrightPath || !output) throw new Error('Usage: node gh51-browser-runner.mjs <browser> <playwright-core index.mjs> <new output>');
const {chromium} = await import(pathToFileURL(resolve(playwrightPath)));
const root = resolve(fileURLToPath(new URL('../../', import.meta.url)));
const mime = {'.js': 'text/javascript', '.json': 'application/json', '.png': 'image/png'};
const server = createServer(async (request, response) => {
  const pathname = new URL(request.url, 'http://localhost').pathname;
  if (pathname === '/') return response.end('<!doctype html><title>Three.js collector</title>');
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
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  const result = await page.evaluate(async () => (await import('/runtimes/threejs/gh51-threejs.js')).measureThreeWorkloads());
  await writeFile(output, JSON.stringify({browser: browser.version(), ...result}, null, 2) + '\n', {flag: 'wx'});
} finally {
  await browser?.close();
  server.close();
}

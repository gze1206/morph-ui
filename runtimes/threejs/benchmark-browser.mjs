import {createServer} from 'node:http';
import {readFile, writeFile} from 'node:fs/promises';
import {pathToFileURL} from 'node:url';

const [browserPath, playwrightPath, output, count = '12'] = process.argv.slice(2);
const repetitions = Number(count);
if (!browserPath || !playwrightPath || !output || !Number.isInteger(repetitions) || repetitions < 2 || repetitions > 200) {
  throw new Error('Usage: node benchmark-browser.mjs <browser executable> <playwright-core index.mjs> <new output> [2–200 repetitions]');
}
const {chromium} = await import(pathToFileURL(playwrightPath));
const root = new URL('../../', import.meta.url);
const files = new Map([
  ...['benchmark-browser.js', 'benchmark-manual.js', 'bindings.js', 'builder.js', 'uil-loader.js', 'vendor/three.module.min.js']
    .map(file => [`/runtimes/threejs/${file}`, 'text/javascript']),
  ...['wrappers.json', 'replay.json'].map(file => [`/tests/fixtures/phase2/${file}`, 'application/json']),
]);
const server = createServer(async ({url}, response) => {
  if (url === '/') {
    response.setHeader('Content-Type', 'text/html');
    response.end('<!doctype html><title>MorphUI benchmark</title><button id="host-before">Before</button><button id="host-after">After</button>');
  } else if (files.has(url)) {
    try {
      const content = await readFile(new URL(url.slice(1), root));
      response.setHeader('Content-Type', files.get(url));
      response.setHeader('Cache-Control', 'public, max-age=600');
      response.end(content);
    } catch {
      response.writeHead(500).end();
    }
  } else response.writeHead(404).end();
});

await new Promise((resolve, reject) => server.listen(0, '127.0.0.1', resolve).once('error', reject));
let browser;
try {
  browser = await chromium.launch({executablePath: browserPath, headless: true,
    args: ['--use-angle=d3d11', '--disable-background-timer-throttling']});
  const page = await browser.newPage({deviceScaleFactor: 1});
  await page.goto(`http://127.0.0.1:${server.address().port}`);
  const report = await page.evaluate(async count => {
    const {measureWrappers} = await import('/runtimes/threejs/benchmark-browser.js');
    return measureWrappers(count);
  }, repetitions);
  await page.locator('#host-before').focus();
  await page.keyboard.press('Tab');
  const focused = await page.evaluate(() => document.activeElement.id);
  report.workloads.wrappers.focus = focused;
  report.workloads.wrappers.conformant &&= focused === 'host-after';
  report.environment.browserVersion = browser.version();
  await writeFile(output, JSON.stringify(report, null, 2) + '\n', {flag: 'wx'});
} finally {
  await browser?.close();
  server.close();
}

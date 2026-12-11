// GH-51 AC-13: measures the performance.now() step of a browser on a page served with the headers the GH-51 collector
// page uses (COOP same-origin, COEP require-corp, so crossOriginIsolated is true) and on the same page without them.
// It reads no pilot sample. The result names the browser version and the steps only, so it can be published.
import {createServer} from 'node:http';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';

const [browserPath, playwrightPath, ...extra] = process.argv.slice(2);
if (!browserPath || !playwrightPath || extra.length) throw new Error('Usage: node tools/measure-gh51-timer-step.mjs <browser> <playwright-core index.mjs>');
const {chromium} = await import(pathToFileURL(resolve(playwrightPath)));

// Reads the clock until it has changed `changes` times (or two seconds pass) and counts each step between readings.
const page = `<!doctype html><script>
function measure(changes) {
  const steps = new Map();
  let last = performance.now(), seen = 0;
  const end = last + 2000;
  while (seen < changes) {
    const now = performance.now();
    if (now !== last) { const step = Math.round((now - last) * 1e6) / 1e6; steps.set(step, (steps.get(step) ?? 0) + 1); last = now; seen++; }
    if (now > end) break;
  }
  const counts = [...steps.entries()].sort((a, b) => a[0] - b[0]);
  return {crossOriginIsolated, changes: seen, minStepMs: counts[0][0], commonSteps: [...steps.entries()].sort((a, b) => b[1] - a[1]).slice(0, 3)
    .map(([stepMs, count]) => ({stepMs, count}))};
}
</script>`;
const server = createServer((request, response) => {
  if (request.url === '/isolated') {
    response.setHeader('Cross-Origin-Opener-Policy', 'same-origin');
    response.setHeader('Cross-Origin-Embedder-Policy', 'require-corp');
  }
  response.setHeader('Content-Type', 'text/html');
  response.end(page);
});
await new Promise(done => server.listen(0, '127.0.0.1', done));
// The same launch as the collector (runtimes/threejs/gh51-browser-runner.mjs).
const browser = await chromium.launch({executablePath: browserPath, headless: true, timeout: 30000, args: ['--use-angle=d3d11']});
try {
  const result = {kind: 'timer-step-observation', browser: browser.version(), timestamp: new Date().toISOString(), method:
    'performance.now() read in a loop until it changed 200000 times or 2 s passed, three runs per page, on a local page with and without COOP/COEP'};
  for (const name of ['isolated', 'plain']) {
    const tab = await browser.newPage();
    await tab.goto(`http://127.0.0.1:${server.address().port}/${name}`);
    result[name] = [];
    for (let run = 0; run < 3; run++) result[name].push(await tab.evaluate('measure(200000)'));
    await tab.close();
  }
  console.log(JSON.stringify(result, null, 2));
} finally {
  await browser.close();
  server.close();
}

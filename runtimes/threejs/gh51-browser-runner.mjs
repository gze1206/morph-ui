import {createServer} from 'node:http';
import {readFile, writeFile} from 'node:fs/promises';
import {fileURLToPath, pathToFileURL} from 'node:url';
import {resolve, sep, extname} from 'node:path';
import {withDeadline} from './gh51-runner-support.mjs';
import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import {verifyGh51CleanSource} from '../../tools/phase2-benchmark.mjs';

const [browserPath, playwrightPath, output, group, workload = 'wrappers', warmupText = '0', ...extra] = process.argv.slice(2);
// GH-51 AC-15: a warm series repeats the group's measurement `warmup` times in the same page and records the next one.
const warmup = /^(0|[1-9][0-9]{0,3})$/.test(warmupText) ? Number(warmupText) : NaN;
if (!browserPath || !playwrightPath || !output || (group && !['pass-off', 'pass-on', 'manual-optimized'].includes(group)) ||
    !['wrappers', 'hud', 'inventory-24', 'inventory-100'].includes(workload) || (workload !== 'wrappers' && !group) ||
    !(warmup >= 0 && warmup <= 1000) || (warmup > 0 && !group) || extra.length) throw new Error('Usage: node gh51-browser-runner.mjs <browser> <playwright-core index.mjs> <new output> [pass-off|pass-on|manual-optimized [wrappers|hud|inventory-24|inventory-100 [warm-up count]]]');
const {chromium} = await import(pathToFileURL(resolve(playwrightPath)));
const root = resolve(fileURLToPath(new URL('../../', import.meta.url)));
const artifactPaths = ['runtimes/threejs/gh51-browser-runner.mjs', 'runtimes/threejs/gh51-runner-support.mjs',
  'runtimes/threejs/gh51-wrapper-group.js', 'runtimes/threejs/gh51-wrapper-compare.js', 'runtimes/threejs/gh51-wrapper-logical.js',
  'runtimes/threejs/builder.js', 'runtimes/threejs/uil-loader.js', 'runtimes/threejs/binding-analysis.js',
  'runtimes/threejs/bindings.js', 'runtimes/threejs/benchmark-manual.js', 'runtimes/threejs/vendor/three.module.min.js',
  'runtimes/threejs/gh51-hud-group.js', 'runtimes/threejs/gh51-hud-compare.js', 'runtimes/threejs/gh51-group-checks.js',
  'runtimes/threejs/benchmark-manual-hud.js', 'runtimes/threejs/gh51-inventory-group.js', 'runtimes/threejs/benchmark-manual-inventory.js',
  'tools/phase2-benchmark.mjs'];
const hudImages = ['hero-portrait', 'health-bar', 'health-fill', 'gold', 'button', 'corner'].map(name => `games/assets/ui/${name}.png`);
// The fixture hash covers the workload document and, for the HUD, its images.
// Inventory first displays load the popup frame and the icon the replay's first state names (100 names a missing file).
const fixturePaths = {hud: ['tests/fixtures/uil-v1/hud.json', ...hudImages],
  'inventory-24': ['tests/fixtures/inventory/24-6.json', 'games/assets/ui/panel-frame-small.png', 'games/assets/items/sword.png'],
  'inventory-100': ['tests/fixtures/inventory/100-10.json', 'games/assets/ui/panel-frame-small.png'],
  wrappers: ['tests/fixtures/phase2/wrappers.json']}[workload];
const replayPath = 'tests/fixtures/phase2/replay.json';
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
async function provenance() {
  const env = Object.fromEntries(Object.entries(process.env).filter(([key]) => !key.toUpperCase().startsWith('GIT_')));
  const sourceCommit = execFileSync('git', ['rev-parse', 'HEAD'], {cwd: root, env, encoding: 'utf8', timeout: 10000}).trim();
  let sourceClean = true;
  try { verifyGh51CleanSource(root, sourceCommit); } catch { sourceClean = false; }
  const artifactFiles = Object.fromEntries(await Promise.all(artifactPaths.map(async path => [path, hash(await readFile(resolve(root, path)))])));
  const fixtureFiles = Object.fromEntries(await Promise.all(fixturePaths.map(async path => [path, hash(await readFile(resolve(root, path)))])));
  const fixtureSha256 = fixturePaths.length === 1 ? fixtureFiles[fixturePaths[0]] : hash(JSON.stringify(fixtureFiles));
  const replaySha256 = hash(await readFile(resolve(root, replayPath)));
  return {sourceCommit, sourceClean, artifactFiles, artifactSha256: hash(JSON.stringify(artifactFiles)), fixtureFiles, fixtureSha256, replaySha256};
}
// Runs in the page. Setup puts two host controls around an empty slot for the collector's canvas; the other modes read
// the focused element and whether a canvas sits in the slot.
function focusStep(mode) {
  if (mode === 'focus:setup') {
    document.body.replaceChildren(...[['button', 'gh51-before'], ['div', 'gh51-canvas-slot'], ['button', 'gh51-after']].map(([tag, id]) => {
      const element = document.createElement(tag);
      element.id = id;
      if (tag === 'button') element.textContent = id;
      return element;
    }));
    return null;
  }
  if (mode === 'focus:attached') return document.querySelector('#gh51-canvas-slot > canvas') !== null;
  const active = document.activeElement;
  return active?.id || active?.tagName?.toLowerCase() || null;
}
const mime = {'.js': 'text/javascript', '.json': 'application/json', '.png': 'image/png'};
const server = createServer(async (request, response) => {
  response.setHeader('Cross-Origin-Opener-Policy', 'same-origin');
  response.setHeader('Cross-Origin-Embedder-Policy', 'require-corp');
  const pathname = new URL(request.url, 'http://localhost').pathname;
  if (pathname === '/') return response.end('<!doctype html><title>Three.js collector</title>');
  const path = resolve(root, `.${pathname}`);
  if (!path.startsWith(root + sep)) return response.writeHead(403).end();
  try {
    const data = await readFile(path);
    response.writeHead(200, {'Content-Type': mime[extname(path)] ?? 'application/octet-stream'}).end(data);
  } catch { response.writeHead(404).end(); }
});
let browser;
try {
  await withDeadline((async () => {
    const before = group ? await provenance() : null;
    await new Promise((resolve, reject) => server.listen(0, '127.0.0.1', resolve).once('error', reject));
    browser = await chromium.launch({executablePath: browserPath, headless: true, timeout: 30000, args: ['--use-angle=d3d11']});
    const page = await browser.newPage({deviceScaleFactor: 1});
    await page.goto(`http://127.0.0.1:${server.address().port}/`);
    const measure = async () => workload === 'hud'
      ? await page.evaluate(async group => (await import('/runtimes/threejs/gh51-hud-group.js')).measureHudGroup(group), group)
      : workload.startsWith('inventory-')
        ? await page.evaluate(async ([group, workload]) => (await import('/runtimes/threejs/gh51-inventory-group.js')).measureInventoryGroup(group, workload), [group, workload])
      : await page.evaluate(async group => group
        ? (await import('/runtimes/threejs/gh51-wrapper-group.js')).measureWrapperGroup(group)
        : (await import('/runtimes/threejs/gh51-threejs.js')).measureThreeWorkloads(), group ?? null);
    // GH-51 AC-9: for a wrapper group the collector puts its canvas between two host controls; Tab must pass over it. This is
    // host focus pass-through only (hostFocus): it does not change the collector's unverified list or its readiness.
    const focusProbe = group && workload === 'wrappers';
    if (focusProbe) await page.evaluate(focusStep, 'focus:setup');
    // GH-51 AC-15: the metrics of each warm-up measurement, so a pilot can see where the values settle. Iteration 0 is the
    // first measurement in this fresh browser process.
    const warmupTrace = [];
    for (let i = 0; i < warmup; i++) warmupTrace.push((await measure())?.metrics ?? null);
    const result = await measure();
    if (group && result && typeof result === 'object') {
      result.warmup = warmup;
      if (warmup > 0) result.warmupTrace = warmupTrace;
    }
    if (focusProbe && result && typeof result === 'object') {
      try {
        await page.focus('#gh51-before');
        await page.keyboard.press('Tab');
        const forward = await page.evaluate(focusStep, 'focus:active');
        await page.keyboard.press('Shift+Tab');
        const backward = await page.evaluate(focusStep, 'focus:active');
        result.hostFocus = {forward, backward, canvasAttached: await page.evaluate(focusStep, 'focus:attached')};
      } catch {
        // A short code: a browser message can name local paths, which would withhold the attempt's records.
        result.hostFocus = {error: 'probe-failed'};
      }
    }
    if (group) {
      const after = await provenance();
      if (before.sourceCommit !== after.sourceCommit || before.artifactSha256 !== after.artifactSha256 ||
          before.fixtureSha256 !== after.fixtureSha256 || before.replaySha256 !== after.replaySha256) throw new Error('Group inputs changed during execution');
      Object.assign(result, after, {sourceClean: before.sourceClean && after.sourceClean});
    }
    const serialized = JSON.stringify({browser: browser.version(), ...result}) + '\n';
    if (output === '-') process.stdout.write(serialized);
    else await writeFile(output, serialized, {flag: 'wx'});
  })(), 120000);
} finally {
  await browser?.close();
  server.close();
}

import {createServer} from 'node:http';
import {readFile, writeFile} from 'node:fs/promises';
import {fileURLToPath, pathToFileURL} from 'node:url';
import {resolve, sep, extname} from 'node:path';
import {withDeadline} from './gh51-runner-support.mjs';
import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import {verifyGh51CleanSource} from '../../tools/phase2-benchmark.mjs';

const [browserPath, playwrightPath, output, group] = process.argv.slice(2);
if (!browserPath || !playwrightPath || !output || (group && !['pass-off', 'pass-on', 'manual-optimized'].includes(group))) throw new Error('Usage: node gh51-browser-runner.mjs <browser> <playwright-core index.mjs> <new output> [pass-off|pass-on|manual-optimized]');
const {chromium} = await import(pathToFileURL(resolve(playwrightPath)));
const root = resolve(fileURLToPath(new URL('../../', import.meta.url)));
const artifactPaths = ['runtimes/threejs/gh51-browser-runner.mjs', 'runtimes/threejs/gh51-runner-support.mjs',
  'runtimes/threejs/gh51-wrapper-group.js', 'runtimes/threejs/gh51-wrapper-compare.js', 'runtimes/threejs/gh51-wrapper-logical.js',
  'runtimes/threejs/builder.js', 'runtimes/threejs/uil-loader.js', 'runtimes/threejs/binding-analysis.js',
  'runtimes/threejs/bindings.js', 'runtimes/threejs/benchmark-manual.js', 'runtimes/threejs/vendor/three.module.min.js',
  'tools/phase2-benchmark.mjs'];
const fixturePaths = ['tests/fixtures/phase2/wrappers.json', 'tests/fixtures/phase2/replay.json'];
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
async function provenance() {
  const env = Object.fromEntries(Object.entries(process.env).filter(([key]) => !key.toUpperCase().startsWith('GIT_')));
  const sourceCommit = execFileSync('git', ['rev-parse', 'HEAD'], {cwd: root, env, encoding: 'utf8', timeout: 10000}).trim();
  let sourceClean = true;
  try { verifyGh51CleanSource(root, sourceCommit); } catch { sourceClean = false; }
  const artifactFiles = Object.fromEntries(await Promise.all(artifactPaths.map(async path => [path, hash(await readFile(resolve(root, path)))])));
  const [fixtureSha256, replaySha256] = await Promise.all(fixturePaths.map(async path => hash(await readFile(resolve(root, path)))));
  return {sourceCommit, sourceClean, artifactFiles, artifactSha256: hash(JSON.stringify(artifactFiles)), fixtureSha256, replaySha256};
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
    const result = await page.evaluate(async group => group
      ? (await import('/runtimes/threejs/gh51-wrapper-group.js')).measureWrapperGroup(group)
      : (await import('/runtimes/threejs/gh51-threejs.js')).measureThreeWorkloads(), group ?? null);
    if (group) {
      const after = await provenance();
      if (before.sourceCommit !== after.sourceCommit || before.artifactSha256 !== after.artifactSha256 ||
          before.fixtureSha256 !== after.fixtureSha256 || before.replaySha256 !== after.replaySha256) throw new Error('Wrapper inputs changed during execution');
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

import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import {readFile} from 'node:fs/promises';
import {homedir, userInfo} from 'node:os';
import {dirname, join, resolve} from 'node:path';
import {fileURLToPath, pathToFileURL} from 'node:url';
import {verifyGh51CleanSource, verifyGh51FileHashes} from './phase2-benchmark.mjs';
import {gh51CollectorExecutionMode, gh51HostObservation} from './gh51-pilot.mjs';

const environmentFields = ['os', 'cpu', 'gpu', 'driver', 'sdk', 'runtime', 'executionMode', 'tfm',
  'engine', 'browser', 'renderer', 'buildMode', 'resolution', 'dpr', 'font', 'vsync',
  'frameLimit', 'backgroundLoad', 'processCache', 'engineCache', 'osFileCache',
  'tieredCompilation', 'tieredPgo', 'readyToRun', 'gcMode', 'concurrentGc',
  'powerPlan', 'cpuClock', 'turbo', 'processPriority', 'affinity', 'unityBackend',
  'profiler', 'debugger', 'counterScope', 'tools'];
const defaultInputs = ['tests/fixtures/phase2/wrappers.json', 'tests/fixtures/phase2/replay.json', 'runtimes/threejs/vendor/three.module.min.js'];
const repo = resolve(fileURLToPath(new URL('..', import.meta.url)));
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
const escape = text => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

function currentPrivacy() {
  let user = null;
  try { user = userInfo().username; } catch {}
  return {home: homedir(), user};
}

// The repository is public. Finds the local home directory (as written, JSON-escaped or with forward slashes), the user
// name used as a path segment, and any per-user directory (C:\Users\..., /home/..., /Users/...).
export function gh51PrivatePaths(text, privacy = currentPrivacy()) {
  const unescaped = String(text).replace(/\\\\/g, '\\');
  const folded = unescaped.replace(/\//g, '\\').toLowerCase();
  const findings = [];
  const home = privacy.home ? privacy.home.replace(/\//g, '\\').toLowerCase() : '';
  if (home && folded.includes(home)) findings.push({kind: 'home directory', match: privacy.home});
  const user = privacy.user?.toLowerCase();
  if (user && user.length > 1 && new RegExp(`(^|\\\\)${escape(user)}(\\\\|$)`, 'm').test(folded)) findings.push({kind: 'user name path segment', match: privacy.user});
  for (const match of folded.matchAll(/(?:^|[^a-z0-9_])((?:[a-z]:)?\\(?:users|home)\\[^\\\s"'`]+)/gm)) findings.push({kind: 'user directory', match: match[1]});
  return findings;
}

// Scans a plan or evidence text, including base64 process output fields (stdoutBase64, stderrBase64, ...).
export function gh51PublicFindings(text, privacy = currentPrivacy()) {
  const findings = gh51PrivatePaths(text, privacy);
  for (const [, field, value] of String(text).matchAll(/"([A-Za-z0-9_]*Base64)"\s*:\s*"([A-Za-z0-9+/=]*)"/g)) {
    for (const finding of gh51PrivatePaths(Buffer.from(value, 'base64').toString('utf8'), privacy)) findings.push({...finding, field});
  }
  return findings;
}

// GH-51 AC-12 AC-14: a pilot plan for the wrappers workload, in the form runGh51PilotBlock accepts, with a fixed section.
// Paths are written as given; the plan is refused if any private path is left in it.
export function buildGh51PilotPlan({commit, node, browser, playwright, inputs, external, host, browserVersion, tools, attempts = 6, timeoutMs = 60000,
  privacy = currentPrivacy()}) {
  const groups = ['pass-off', 'pass-on', 'manual-optimized'];
  const environment = Object.fromEntries(environmentFields.map(field => [field, {status: 'unobserved', reason: 'not collected by the pilot plan generator'}]));
  for (const field of ['os', 'cpu', 'runtime']) environment[field] = {status: 'observed', value: host[field]};
  environment.browser = {status: 'observed', value: browserVersion};
  environment.tools = {status: 'observed', value: tools};
  environment.profiler = {status: 'observed', value: 'not-attached'};
  environment.debugger = {status: 'observed', value: 'not-attached'};
  environment.executionMode = {status: 'observed', value: gh51CollectorExecutionMode};
  environment.unityBackend = {status: 'not-applicable', reason: 'Three.js pilot in a browser'};
  const plan = {
    kind: 'pilot', cache: 'cold',
    target: {engine: 'threejs', workload: 'wrappers', stage: 'display'},
    groups,
    commands: Object.fromEntries(groups.map(group => [group, {file: node, args: ['runtimes/threejs/gh51-browser-runner.mjs', browser, playwright, '-', group]}])),
    metrics: ['prepare-ms', 'first-draw-ms', 'frame-ms'].map(name => ({name, unit: 'ms', direction: 'lower-is-better'})),
    timeoutMs,
    summary: {attempts, comparisons: [{baseline: 'pass-off', candidate: 'pass-on'}, {baseline: 'pass-off', candidate: 'manual-optimized'}]},
    fixed: {source: {commit}, inputs, external, environment},
  };
  const bytes = Buffer.from(JSON.stringify(plan, null, 2) + '\n');
  const findings = gh51PublicFindings(bytes.toString('utf8'), privacy);
  if (findings.length) throw new Error(`Pilot plan names a private path: ${findings.map(x => `${x.kind} ${x.match}`).join('; ')}`);
  return bytes;
}

// Reads the facts for a plan on this host: the clean HEAD of the running code, input and external hashes, the node
// version the commands run, the browser version Playwright reports and the Playwright version.
export async function makeGh51PilotPlan({node, browser, playwright, attempts, timeoutMs}) {
  const commit = execFileSync('git', ['rev-parse', 'HEAD'], {cwd: repo, encoding: 'utf8'}).trim();
  verifyGh51CleanSource(repo, commit);
  const inputs = await verifyGh51FileHashes(repo, await Promise.all(defaultInputs.map(async path => ({path, sha256: sha256(await readFile(join(repo, path)))}))));
  const external = await Promise.all([node, browser, playwright].map(async path => ({path, sha256: sha256(await readFile(path))})));
  const host = {...gh51HostObservation(), runtime: `node ${execFileSync(node, ['-p', 'process.version'], {encoding: 'utf8'}).trim()}`};
  const {chromium} = await import(pathToFileURL(playwright).href);
  const instance = await chromium.launch({executablePath: browser, headless: true, timeout: 30000});
  let browserVersion;
  try { browserVersion = instance.version(); } finally { await instance.close(); }
  const tools = `playwright-core ${JSON.parse(await readFile(join(dirname(playwright), 'package.json'), 'utf8')).version}`;
  return buildGh51PilotPlan({commit, node, browser, playwright, inputs, external, host, browserVersion, tools, attempts, timeoutMs});
}

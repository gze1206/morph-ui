import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import {readFile} from 'node:fs/promises';
import {dirname, join, resolve} from 'node:path';
import {fileURLToPath, pathToFileURL} from 'node:url';
import {verifyGh51CleanSource, verifyGh51FileHashes} from './phase2-benchmark.mjs';
import {gh51CollectorExecutionMode, gh51HostObservation} from './gh51-pilot.mjs';
import {currentGh51Privacy, describeGh51Findings, gh51PrivatePaths, gh51PublicFindings} from './gh51-public.mjs';
import {gh51WarmPilotPlanRules, gh51WarmPilotRules} from './gh51-warm-pilot.mjs';

export {gh51PrivatePaths, gh51PublicFindings};

const environmentFields = ['os', 'cpu', 'gpu', 'driver', 'sdk', 'runtime', 'executionMode', 'tfm',
  'engine', 'browser', 'renderer', 'buildMode', 'resolution', 'dpr', 'font', 'vsync',
  'frameLimit', 'backgroundLoad', 'processCache', 'engineCache', 'osFileCache',
  'tieredCompilation', 'tieredPgo', 'readyToRun', 'gcMode', 'concurrentGc',
  'powerPlan', 'cpuClock', 'turbo', 'processPriority', 'affinity', 'unityBackend',
  'profiler', 'debugger', 'counterScope', 'tools'];
const defaultInputs = ['tests/fixtures/phase2/wrappers.json', 'tests/fixtures/phase2/replay.json', 'runtimes/threejs/vendor/three.module.min.js'];
const repo = resolve(fileURLToPath(new URL('..', import.meta.url)));
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
// GH-51 AC-12 AC-14 AC-15: a pilot plan for the wrappers workload, in the form runGh51PilotBlock accepts, with a fixed
// section. A warm pilot (`cache: "warm"`) registers its warm-up count and the rules its summary applies, and every
// collector command names the workload and that count. Paths are written as given; the plan is refused if any private path is left in it.
export function buildGh51PilotPlan({commit, node, browser, playwright, inputs, external, host, browserVersion, tools, attempts = 6, timeoutMs = 60000,
  cache = 'cold', warmup, privacy = currentGh51Privacy()}) {
  if (!['cold', 'warm'].includes(cache)) throw new Error('Invalid pilot cache');
  if (cache === 'warm' && !(Number.isSafeInteger(warmup) && warmup >= 1 && warmup <= 1000)) throw new Error('A warm pilot needs a warm-up count from 1 to 1000');
  if (cache === 'cold' && warmup !== undefined) throw new Error('A cold pilot takes no warm-up count');
  // GH-51 AC-13: the tail diagnostics need iterations before the tail. Plans with the policy warm-up count (60) already
  // meet this; the check stays for rules with a shorter policy.
  if (cache === 'warm' && warmup <= gh51WarmPilotRules.tailIterations) throw new Error(`A warm pilot needs more warm-ups than the ${gh51WarmPilotRules.tailIterations}-iteration tail`);
  // GH-51 AC-13: the candidate values are those of the policy warm-up count, so the pilot must reach it.
  if (cache === 'warm' && warmup < gh51WarmPilotRules.warmupPolicy) throw new Error(`A warm pilot needs at least the policy ${gh51WarmPilotRules.warmupPolicy} warm-ups`);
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
    kind: 'pilot', cache, ...(cache === 'warm' ? {warmup, rules: gh51WarmPilotPlanRules()} : {}),
    target: {engine: 'threejs', workload: 'wrappers', stage: 'display'},
    groups,
    commands: Object.fromEntries(groups.map(group => [group, {file: node, args: ['runtimes/threejs/gh51-browser-runner.mjs', browser, playwright, '-', group,
      ...(cache === 'warm' ? ['wrappers', String(warmup)] : [])]}])),
    metrics: ['prepare-ms', 'first-draw-ms', 'frame-ms'].map(name => ({name, unit: 'ms', direction: 'lower-is-better'})),
    timeoutMs,
    summary: {attempts, comparisons: [{baseline: 'pass-off', candidate: 'pass-on'}, {baseline: 'pass-off', candidate: 'manual-optimized'}]},
    fixed: {source: {commit}, inputs, external, environment},
  };
  const bytes = Buffer.from(JSON.stringify(plan, null, 2) + '\n');
  const findings = gh51PublicFindings(bytes.toString('utf8'), privacy);
  // The error names kinds only, so it can be pasted into a log or a comment.
  if (findings.length) throw new Error(`Pilot plan names a private path (${describeGh51Findings(findings)})`);
  return bytes;
}

// Reads the facts for a plan on this host: the clean HEAD of the running code, input and external hashes, the node
// version the commands run, the browser version Playwright reports and the Playwright version.
export async function makeGh51PilotPlan({node, browser, playwright, attempts, timeoutMs, cache, warmup, privacy}) {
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
  return buildGh51PilotPlan({commit, node, browser, playwright, inputs, external, host, browserVersion, tools, attempts, timeoutMs, cache, warmup, privacy});
}

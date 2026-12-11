import {lstat, readFile, writeFile} from 'node:fs/promises';
import {isAbsolute, resolve} from 'node:path';
import {createHash} from 'node:crypto';
import {fileURLToPath} from 'node:url';
import {cpus, arch, release, type} from 'node:os';
import {gh51BlockOrder, gh51EnvironmentGaps, verifyGh51CleanSource, verifyGh51FileHashes, verifyGh51Registration, writeGh51RawSamples} from './phase2-benchmark.mjs';
import {gh51PilotIsolation, runGh51PilotJobBlock, runGh51PilotTreeBlock} from './gh51-pilot-process.mjs';
import {verifyGh51RegistrationEvidence} from './gh51-registration.mjs';
import {currentGh51Privacy, describeGh51Findings, gh51PublicFindings} from './gh51-public.mjs';

// Host facts the runner can read itself. A fixed plan must record them as observed, with these exact strings.
export function gh51HostObservation() {
  return {os: `${type()} ${release()} ${arch()}`, cpu: cpus()[0]?.model?.trim() || 'unknown', runtime: `node ${process.version}`};
}

// The only variables the job helper and the collectors receive (names compared without case). Many others load code:
// NODE_OPTIONS and NODE_PATH, DOTNET_STARTUP_HOOKS and CORECLR_* in the .NET job helper, OPENSSL_CONF in node. On Windows
// libuv adds HOMEDRIVE, HOMEPATH, LOGONSERVER, USERDOMAIN, USERNAME and USERPROFILE to every environment node spawns with,
// so they are listed rather than left to appear unrecorded.
export const gh51CollectorAllowedVariables = ['ComSpec', 'HOMEDRIVE', 'HOMEPATH', 'LOGONSERVER', 'NUMBER_OF_PROCESSORS', 'OS', 'PATH',
  'PATHEXT', 'PROCESSOR_ARCHITECTURE', 'SystemDrive', 'SystemRoot', 'TEMP', 'TMP', 'TMPDIR', 'USERDOMAIN', 'USERNAME', 'USERPROFILE', 'windir'];

// The execution mode a fixed plan registers: the block enforces it with gh51CollectorEnvironment.
export const gh51CollectorExecutionMode = `node without options; collector environment limited to ${gh51CollectorAllowedVariables.join(', ')}`;

// A runner whose environment sets NODE_OPTIONS or NODE_PATH is refused (they already apply to the runner). The groups run
// with the allow-listed variables only. The record names the variables passed and removed (names only, never values) and
// the runner's own node options, which spawned collectors do not inherit; the pilot CLI refuses those.
export function gh51CollectorEnvironment(env = process.env, execArgv = process.execArgv) {
  const refused = Object.keys(env).filter(key => /^node_(options|path)$/i.test(key));
  if (refused.length) throw new Error(`Pilot runner environment sets ${refused.map(key => key.toUpperCase()).join(', ')}`);
  const allowed = new Set(gh51CollectorAllowedVariables.map(name => name.toLowerCase()));
  const passed = Object.keys(env).filter(key => allowed.has(key.toLowerCase())).sort();
  const removed = Object.keys(env).filter(key => !allowed.has(key.toLowerCase())).sort();
  return {env: Object.fromEntries(passed.map(key => [key, env[key]])), record: {execArgv: [...execArgv], passed, removed}};
}

// The repository the running pilot code comes from: the collector, this module and the job wrapper all live here.
const sourceRoot = resolve(fileURLToPath(new URL('..', import.meta.url)));
const sameFile = (a, b) => process.platform === 'win32' ? resolve(a).toLowerCase() === resolve(b).toLowerCase() : resolve(a) === resolve(b);
const fileSha256 = async path => createHash('sha256').update(await readFile(path)).digest('hex');

// Files outside the repository that the commands run (node, browser, Playwright), fixed by absolute path and SHA-256.
async function verifyExternal(external) {
  if (!Array.isArray(external) || !external.length) throw new Error('Invalid external files');
  for (const entry of external) {
    if (typeof entry?.path !== 'string' || !isAbsolute(entry.path) || !/^[0-9a-f]{64}$/.test(entry.sha256 ?? '') ||
        Object.keys(entry).some(key => key !== 'path' && key !== 'sha256')) throw new Error('Invalid external file entry');
    let actual;
    try { actual = await fileSha256(entry.path); } catch (error) { throw new Error(`External file is not readable: ${error.message}`); }
    if (actual !== entry.sha256) throw new Error(`External file hash mismatch: ${entry.path}`);
  }
  return external.map(({path, sha256}) => ({path, sha256}));
}

// GH-51 AC-12: the plan's fixed section names the clean source commit of the running code, input and external file
// hashes and the environment record.
export async function checkGh51Fixed(fixed, cwd, plan) {
  if (!fixed || typeof fixed !== 'object' || Array.isArray(fixed) ||
      Object.keys(fixed).some(key => !['source', 'inputs', 'external', 'environment'].includes(key))) throw new Error('Invalid fixed plan section');
  if (!sameFile(cwd, sourceRoot)) throw new Error('Pilot cwd is not the source root of the running code');
  verifyGh51CleanSource(sourceRoot, fixed.source?.commit);
  const inputs = await verifyGh51FileHashes(sourceRoot, fixed.inputs);
  const external = await verifyExternal(fixed.external);
  for (const group of plan.groups) {
    const command = plan.commands[group];
    for (const file of [command.file, command.args[1], command.args[2]]) {
      if (!external.some(entry => sameFile(entry.path, file))) throw new Error(`External files do not cover ${group} command file ${file}`);
    }
  }
  const environmentGaps = gh51EnvironmentGaps(fixed.environment);
  const host = gh51HostObservation();
  for (const field of [...Object.keys(host), 'browser']) {
    if (fixed.environment[field].status !== 'observed') throw new Error(`Environment field must be observed: ${field}`);
  }
  for (const field of Object.keys(host)) {
    if (fixed.environment[field].value !== host[field]) throw new Error(`Environment does not match plan: ${field}`);
  }
  if (fixed.environment.executionMode.status !== 'observed' || fixed.environment.executionMode.value !== gh51CollectorExecutionMode) {
    throw new Error('Environment does not match plan: executionMode');
  }
  return {applied: true, source: {root: sourceRoot, commit: fixed.source.commit, clean: true}, inputs, external, host, environmentGaps};
}

// A collector reports its own source and browser; they must be the ones the plan fixes.
export function collectorMismatch(fixed, data) {
  if (data.sourceCommit !== fixed.source.commit || data.sourceClean !== true) return 'collector source does not match the fixed clean commit';
  if (data.browser !== fixed.environment.browser.value) return 'collector browser does not match the fixed environment';
  return null;
}

// After the groups: the same source, inputs and external files, reported rather than thrown so the block's records are kept.
export async function recheckGh51Fixed(fixed) {
  let source = 'clean', inputs = 'unchanged', external = 'unchanged';
  try { verifyGh51CleanSource(sourceRoot, fixed.source.commit); } catch { source = 'dirty'; }
  try { await verifyGh51FileHashes(sourceRoot, fixed.inputs); } catch { inputs = 'changed'; }
  try { await verifyExternal(fixed.external); } catch { external = 'changed'; }
  return {source, inputs, external};
}

// This connector is deliberately pilot-only. Registration metadata alone is not proof of a GitHub record: pass the
// evidence from authenticateGh51Registration as `registration`; without it the block records authenticated: false.
export async function runGh51PilotBlock({planBytes, freeze, start, runId, blockIndex, cwd, output, registration = null, requireFixed = false, isolationProbe = gh51PilotIsolation,
  publicCheck = false, privacy = currentGh51Privacy()}) {
  const plan = verifyGh51Registration(planBytes, freeze, start);
  if (registration) await verifyGh51RegistrationEvidence(planBytes, freeze, start, registration);
  const registrationRecord = registration ? {authenticated: true, ...registration} : {authenticated: false};
  const order = gh51BlockOrder(plan.groups, blockIndex);
  const expectedGroups = ['pass-off', 'pass-on', 'manual-optimized'];
  // GH-51 AC-15: a cold pilot has no warm-up count; a warm pilot registers one from 1 to 1000.
  const warm = plan.cache === 'warm';
  if (plan.kind !== 'pilot' || !['cold', 'warm'].includes(plan.cache) ||
      (warm ? !(Number.isSafeInteger(plan.warmup) && plan.warmup >= 1 && plan.warmup <= 1000) : Object.hasOwn(plan, 'warmup')) ||
      !runId?.startsWith('pilot-') || runId.length <= 6 ||
      plan.target?.engine !== 'threejs' || plan.target?.workload !== 'wrappers' || plan.target?.stage !== 'display' ||
      Object.keys(plan.target).some(key => !['engine', 'workload', 'stage'].includes(key)) ||
      plan.groups.length !== 3 || expectedGroups.some(group => !plan.groups.includes(group)) ||
      !Array.isArray(plan.metrics) || !plan.metrics.length || plan.metrics.some(metric =>
        !metric || typeof metric.name !== 'string' || !metric.name.trim() || metric.unit !== 'ms') ||
      new Set(plan.metrics.map(metric => metric.name)).size !== plan.metrics.length) throw new Error('Invalid pilot plan');
  const pathKey = path => { const value = resolve(cwd, path); return process.platform === 'win32' ? value.toLowerCase() : value; };
  const runnerPath = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
  const first = plan.commands?.[plan.groups[0]];
  for (const group of plan.groups) {
    const command = plan.commands?.[group];
    if (!command || typeof command.file !== 'string' || pathKey(command.file) !== pathKey(process.execPath) ||
        !Array.isArray(command.args) || command.args.length !== (warm ? 7 : 5) || command.args.some(x => typeof x !== 'string' || !x || x.includes('\0')) ||
        pathKey(command.args[0]) !== pathKey(runnerPath) || command.args[3] !== '-' || command.args[4] !== group ||
        (warm && (command.args[5] !== plan.target.workload || command.args[6] !== String(plan.warmup))) ||
        command.args[1] !== first?.args?.[1] || command.args[2] !== first?.args?.[2]) throw new Error('Invalid pilot collector command');
  }
  const processOutput = output + '.processes.json';
  for (const path of [output, processOutput]) {
    try { await lstat(path); throw new Error('Pilot output already exists'); }
    catch (error) { if (error.code !== 'ENOENT') throw error; }
  }
  const node = gh51CollectorEnvironment();
  if (requireFixed && !plan.fixed) throw new Error('Pilot plan has no fixed section');
  const fixed = plan.fixed ? await checkGh51Fixed(plan.fixed, cwd, plan) : {applied: false};
  // ADR 0005: Windows groups run in a job; other platforms keep the process-group fallback.
  const isolation = await isolationProbe();
  const runBlock = isolation.method === 'windows-job' ? runGh51PilotJobBlock : runGh51PilotTreeBlock;
  const processRecords = await runBlock(plan.groups, blockIndex, plan.commands, {cwd, timeoutMs: plan.timeoutMs, maxBytes: 1048576, env: node.env});
  const samples = [];
  for (const [position, processRecord] of processRecords.entries()) {
    let data, failure;
    if (processRecord.status !== 'ok') failure = `pilot process ${processRecord.status}`;
    else {
      try {
        data = JSON.parse(Buffer.from(processRecord.stdoutBase64, 'base64').toString('utf8'));
        if (data.group !== processRecord.group || data.engine !== plan.target.engine || data.workload !== plan.target.workload ||
            data.stage !== plan.target.stage || !data.metrics || typeof data.metrics !== 'object') throw new Error('target, group or metrics mismatch');
      } catch { failure = 'invalid pilot collector output'; }
      if (!failure && plan.fixed) failure = collectorMismatch(plan.fixed, data);
    }
    for (const metric of plan.metrics) {
      const value = data?.metrics?.[metric.name];
      const sample = {...plan.target, group: processRecord.group,
        block: blockIndex, position, order, cache: plan.cache, metric: metric.name, unit: metric.unit};
      if (failure) samples.push({...sample, status: 'failed', value: null, reason: failure});
      else if (!Number.isFinite(value) || value < 0) samples.push({...sample, status: 'missing', value: null, reason: 'pilot collector did not produce a valid metric'});
      else samples.push({...sample, status: 'excluded', value, reason: 'pilot sample; not a registered formal measurement'});
    }
  }
  // ADR 0005: the helper must be the same after the block as before it, or the record may not describe what ran.
  let isolationAfter;
  try { isolationAfter = JSON.stringify(await isolationProbe()) === JSON.stringify(isolation) ? 'unchanged' : 'changed'; }
  catch { isolationAfter = 'unverified'; }
  if (fixed.applied) fixed.after = await recheckGh51Fixed(plan.fixed);
  const blockValid = false; // Pilot samples cannot count toward the formal target.
  const processesComplete = processRecords.every(record => record.status === 'ok') && samples.every(sample => sample.status === 'excluded') &&
    isolationAfter === 'unchanged' && (!fixed.applied || (fixed.after.source === 'clean' && fixed.after.inputs === 'unchanged' && fixed.after.external === 'unchanged'));
  // The repository is public. With publicCheck (the CLI always sets it) nothing is written if the evidence or the samples
  // name a private path, decoded forms included; the error names kinds only.
  const evidence = {pilot: true, freeze, start, registration: registrationRecord, fixed, node: node.record, runId, blockIndex, blockValid, processesComplete, isolation, isolationAfter, publicCheck: publicCheck ? {applied: true, findings: 0} : {applied: false}, processRecords};
  if (publicCheck) {
    const findings = [...gh51PublicFindings(JSON.stringify(evidence), privacy), ...gh51PublicFindings(JSON.stringify({planId: start.planId, runId, samples}), privacy)];
    if (findings.length) throw new Error(`Pilot evidence names a private path (${describeGh51Findings(findings)}); nothing was written`);
  }
  await writeFile(processOutput, JSON.stringify(evidence) + '\n', {flag: 'wx'});
  await writeGh51RawSamples(output, {planId: start.planId, runId}, samples);
  return {pilot: true, blockValid, processesComplete, order, processOutput, isolation, isolationAfter, fixed, processRecords, samples};
}

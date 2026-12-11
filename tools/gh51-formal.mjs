import {lstat, mkdir, readFile, writeFile} from 'node:fs/promises';
import {join, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';
import {createHash} from 'node:crypto';
import {gh51BlockOrder, gh51BlockProgress, verifyGh51Registration, verifyGh51Thresholds, writeGh51RawSamples} from './phase2-benchmark.mjs';
import {gh51PilotIsolation, runGh51PilotJobBlock, runGh51PilotTreeBlock} from './gh51-pilot-process.mjs';
import {checkGh51Fixed, collectorMismatch, gh51CollectorEnvironment, recheckGh51Fixed} from './gh51-pilot.mjs';
import {verifyGh51RegistrationEvidence} from './gh51-registration.mjs';
import {currentGh51Privacy, describeGh51Findings, gh51PublicFindings} from './gh51-public.mjs';

// The mechanical validity rule a formal plan registers by name. An attempt is valid only if all of these hold; metric
// values are checked for being finite and non-negative, never compared:
// - every group's process ended `ok` (the job helper confirmed an empty job, or the process group was stopped cleanly);
// - every collector output parses and names the plan's target and its group, and reports the series' warm-up count;
// - with a fixed section, every collector reports the fixed clean commit and browser;
// - every collector reports replayPass true and hasPixels true, and all groups report the same frameSha256;
// - every registered metric is a finite, non-negative number;
// - after the groups, the isolation record and (with a fixed section) the source, inputs and external files are unchanged.
export const gh51FormalValidityRule = 'gh51-formal-v1';

const expectedGroups = ['pass-off', 'pass-on', 'manual-optimized'];
const runnerPath = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
const isObject = value => value && typeof value === 'object' && !Array.isArray(value);
const onlyKeys = (value, keys) => isObject(value) && Object.keys(value).every(key => keys.includes(key));

// GH-51 AC-11 AC-13 AC-15: what a formal plan must register before it runs.
export function verifyGh51FormalPlan(plan) {
  if (!isObject(plan) || plan.kind !== 'formal') throw new Error('Invalid formal plan kind');
  if (!onlyKeys(plan, ['kind', 'target', 'groups', 'commands', 'metrics', 'timeoutMs', 'series', 'validity', 'runs', 'comparisons', 'fixed'])) throw new Error('Invalid formal plan fields');
  if (!onlyKeys(plan.target, ['engine', 'workload', 'stage']) || plan.target.engine !== 'threejs' ||
      !['wrappers', 'hud', 'inventory-24', 'inventory-100'].includes(plan.target.workload) || plan.target.stage !== 'display') throw new Error('Invalid formal target');
  if (!Array.isArray(plan.groups) || plan.groups.length !== 3 || expectedGroups.some(group => !plan.groups.includes(group))) throw new Error('Invalid formal groups');
  gh51BlockOrder(plan.groups, 0);
  const pathKey = path => { const value = resolve(path); return process.platform === 'win32' ? value.toLowerCase() : value; };
  const first = plan.commands?.[plan.groups[0]];
  for (const group of plan.groups) {
    const command = plan.commands?.[group];
    if (!onlyKeys(command, ['file', 'args']) || typeof command.file !== 'string' || !command.file || !Array.isArray(command.args) || command.args.length !== 5 ||
        command.args.some(x => typeof x !== 'string' || !x || x.includes('\0')) || command.args[3] !== '-' || command.args[4] !== group ||
        command.args[0] !== first.args[0] || command.args[1] !== first.args[1] || command.args[2] !== first.args[2] || command.file !== first.file) throw new Error('Invalid formal collector command');
  }
  if (!Array.isArray(plan.metrics) || !plan.metrics.length || plan.metrics.some(metric => !onlyKeys(metric, ['name', 'unit', 'direction']) ||
      typeof metric.name !== 'string' || !metric.name.trim() || metric.unit !== 'ms' || !['lower-is-better', 'higher-is-better'].includes(metric.direction)) ||
      new Set(plan.metrics.map(metric => metric.name)).size !== plan.metrics.length) throw new Error('Invalid formal metrics');
  if (!Number.isSafeInteger(plan.timeoutMs) || plan.timeoutMs < 1 || plan.timeoutMs > 120000) throw new Error('Invalid formal timeout');
  if (!Array.isArray(plan.series) || !plan.series.length || plan.series.length > 2 ||
      new Set(plan.series.map(series => series?.cache)).size !== plan.series.length) throw new Error('Invalid formal series');
  for (const series of plan.series) {
    if (!onlyKeys(series, ['cache', 'warmup', 'validTarget', 'maxAttempts']) || !['cold', 'warm'].includes(series.cache) ||
        !Number.isSafeInteger(series.warmup) || (series.cache === 'cold' ? series.warmup !== 0 : series.warmup < 1 || series.warmup > 1000)) throw new Error('Invalid formal series');
    gh51BlockProgress(series, []);
    if (series.maxAttempts > 10000) throw new Error('Invalid formal series');
  }
  if (plan.validity !== gh51FormalValidityRule) throw new Error('Invalid formal validity rule');
  if (!onlyKeys(plan.runs, ['count', 'minIntervalMinutes']) || !Number.isSafeInteger(plan.runs.count) || plan.runs.count < 2 ||
      !Number.isFinite(plan.runs.minIntervalMinutes) || plan.runs.minIntervalMinutes < 0) throw new Error('Invalid formal runs');
  if (!Array.isArray(plan.comparisons) || !plan.comparisons.length) throw new Error('Invalid formal comparisons');
  const metrics = new Map(plan.metrics.map(metric => [metric.name, metric]));
  for (const comparison of plan.comparisons) {
    verifyGh51Thresholds(comparison);
    if (!plan.groups.includes(comparison.baseline) || !plan.groups.includes(comparison.candidate)) throw new Error('Invalid formal comparison groups');
    if (comparison.primary.workload !== plan.target.workload) throw new Error('Invalid formal comparison workload');
    for (const item of [comparison.primary, ...comparison.guardrails]) {
      const metric = metrics.get(item.metric);
      if (!metric || metric.unit !== item.unit || metric.direction !== item.direction) throw new Error(`Formal comparison metric is not registered: ${item.metric}`);
    }
  }
  return plan;
}

const exists = async path => { try { await lstat(path); return true; } catch (error) { if (error.code === 'ENOENT') return false; throw error; } };
const readJson = async path => JSON.parse(await readFile(path, 'utf8'));

// One attempt of one series: every group once in the attempt's permutation order.
async function runAttempt(plan, series, attempt, context) {
  const order = gh51BlockOrder(plan.groups, attempt);
  const isolation = await context.isolationProbe();
  const runBlock = isolation.method === 'windows-job' ? runGh51PilotJobBlock : runGh51PilotTreeBlock;
  // The collector takes the workload and the series' warm-up count after the registered arguments.
  const commands = Object.fromEntries(plan.groups.map(group => [group, {file: plan.commands[group].file,
    args: [...plan.commands[group].args, plan.target.workload, String(series.warmup)]}]));
  const processRecords = await runBlock(plan.groups, attempt, commands, {cwd: context.cwd, timeoutMs: plan.timeoutMs, maxBytes: 1048576, env: context.node.env});
  const invalidReasons = [];
  const outputs = processRecords.map(record => {
    if (record.status !== 'ok') { invalidReasons.push(`${record.group}: process ${record.status}`); return {record, failure: `process ${record.status}`}; }
    let data;
    try {
      data = JSON.parse(Buffer.from(record.stdoutBase64, 'base64').toString('utf8'));
      if (data.group !== record.group || data.engine !== plan.target.engine || data.workload !== plan.target.workload ||
          data.stage !== plan.target.stage || !isObject(data.metrics)) throw new Error('target');
    } catch { invalidReasons.push(`${record.group}: invalid collector output`); return {record, failure: 'invalid collector output'}; }
    const problems = [];
    if (data.warmup !== series.warmup) problems.push('warm-up count does not match the series');
    if (plan.fixed) { const mismatch = collectorMismatch(plan.fixed, data); if (mismatch) problems.push(mismatch); }
    if (data.replayPass !== true) problems.push('replay did not pass');
    if (data.hasPixels !== true) problems.push('no pixels drawn');
    for (const metric of plan.metrics) {
      const value = data.metrics[metric.name];
      if (!Number.isFinite(value) || value < 0) problems.push(`no valid ${metric.name}`);
    }
    for (const problem of problems) invalidReasons.push(`${record.group}: ${problem}`);
    return {record, data, failure: problems.length ? problems.join('; ') : null};
  });
  const frames = new Set(outputs.filter(x => x.data).map(x => x.data.frameSha256));
  if (outputs.every(x => x.data) && (frames.size !== 1 || ![...frames].every(x => /^[0-9a-f]{64}$/.test(x ?? '')))) invalidReasons.push('frame differs between groups');
  let isolationAfter;
  try { isolationAfter = JSON.stringify(await context.isolationProbe()) === JSON.stringify(isolation) ? 'unchanged' : 'changed'; }
  catch { isolationAfter = 'unverified'; }
  if (isolationAfter !== 'unchanged') invalidReasons.push(`isolation ${isolationAfter}`);
  const fixedAfter = plan.fixed ? await recheckGh51Fixed(plan.fixed) : null;
  const environmentChanged = fixedAfter && (fixedAfter.source !== 'clean' || fixedAfter.inputs !== 'unchanged' || fixedAfter.external !== 'unchanged');
  if (environmentChanged) invalidReasons.push('fixed source, inputs or external files changed');
  const blockValid = invalidReasons.length === 0;
  const samples = [];
  for (const [position, {record, data, failure}] of outputs.entries()) {
    for (const metric of plan.metrics) {
      const sample = {...plan.target, group: record.group, block: attempt, position, order, cache: series.cache, metric: metric.name, unit: metric.unit};
      const value = data?.metrics?.[metric.name];
      if (failure) samples.push({...sample, status: 'failed', value: null, reason: failure});
      else if (!blockValid) samples.push({...sample, status: 'excluded', value, reason: `attempt invalid: ${invalidReasons.join('; ')}`});
      else samples.push({...sample, status: 'ok', value});
    }
  }
  return {evidence: {formal: true, series: series.cache, warmup: series.warmup, attempt, order, blockValid, invalidReasons,
    validity: plan.validity, isolation, isolationAfter, fixedAfter, processRecords}, samples, stop: Boolean(environmentChanged)};
}

// A start marker without results: the attempt is recorded as interrupted and invalid, never run again.
function interruptedAttempt(plan, series, attempt) {
  const order = gh51BlockOrder(plan.groups, attempt);
  const samples = order.flatMap((group, position) => plan.metrics.map(metric => ({...plan.target, group, block: attempt, position, order,
    cache: series.cache, metric: metric.name, unit: metric.unit, status: 'failed', value: null, reason: 'attempt interrupted before its results were written'})));
  return {evidence: {formal: true, series: series.cache, warmup: series.warmup, attempt, order, blockValid: false, interrupted: true,
    invalidReasons: ['attempt interrupted before its results were written'], validity: plan.validity, processRecords: []}, samples};
}

// GH-51 AC-13 AC-14 AC-15 AC-16: runs or resumes one registered formal run in `outputDir`. Each series (cold, then warm)
// runs attempts in permutation order until gh51BlockProgress says complete or defer, deciding validity only with the
// registered rule. `attemptLimit` caps the attempts this invocation starts, so a run can stop and resume. The run's start
// (plan ID and UTC time; `start` when given, as the CLI authenticates with it first) is written once, before the first
// attempt, and kept on resume.
export async function runGh51FormalRun({planBytes, freeze, runId, cwd, outputDir, registration = null, requireFixed = false, publicCheck = false,
  privacy = currentGh51Privacy(), isolationProbe = gh51PilotIsolation, attemptLimit = Infinity, start = null, now = () => new Date().toISOString()}) {
  if (typeof runId !== 'string' || !/^formal-[A-Za-z0-9._-]+$/.test(runId)) throw new Error('Invalid formal run ID');
  const planId = createHash('sha256').update(planBytes).digest('hex');
  const runFile = join(outputDir, 'run.json');
  let run;
  if (await exists(runFile)) {
    run = await readJson(runFile);
    if (run.runId !== runId) throw new Error('Output directory belongs to another run');
    if (run.start?.planId !== planId) throw new Error('Output directory belongs to another plan');
  } else run = {runId, start: start ?? {planId, timestamp: now()}};
  const plan = verifyGh51FormalPlan(verifyGh51Registration(planBytes, freeze, run.start));
  if (registration) await verifyGh51RegistrationEvidence(planBytes, freeze, run.start, registration);
  if (requireFixed && !plan.fixed) throw new Error('Formal plan has no fixed section');
  for (const group of plan.groups) {
    const key = path => { const value = resolve(cwd, path); return process.platform === 'win32' ? value.toLowerCase() : value; };
    if (key(plan.commands[group].args[0]) !== key(runnerPath) || key(plan.commands[group].file) !== key(process.execPath)) throw new Error('Invalid formal collector command');
  }
  const node = gh51CollectorEnvironment();
  const fixed = plan.fixed ? await checkGh51Fixed(plan.fixed, cwd, plan) : {applied: false};
  const write = async (path, text) => {
    if (publicCheck) {
      const findings = gh51PublicFindings(text, privacy);
      if (findings.length) throw new Error(`Formal evidence names a private path (${describeGh51Findings(findings)}); nothing was written`);
    }
    await writeFile(path, text, {flag: 'wx'});
  };
  await mkdir(outputDir, {recursive: true});
  if (!await exists(runFile)) {
    await write(runFile, JSON.stringify({...run, registration: registration ? {authenticated: true, ...registration} : {authenticated: false}, fixed, node: node.record,
      publicCheck: publicCheck ? {applied: true} : {applied: false}}) + '\n');
  }
  const context = {cwd, node, isolationProbe};
  let started = 0, stopped = false;
  const results = [];
  for (const series of plan.series) {
    const validity = [];
    for (let attempt = 0; ; attempt++) {
      const base = join(outputDir, `${series.cache}-${attempt}`);
      const output = base + '.jsonl', processes = output + '.processes.json', marker = base + '.started.json';
      if (await exists(processes)) { validity.push((await readJson(processes)).blockValid === true); continue; }
      if (await exists(output)) throw new Error(`Attempt ${series.cache}-${attempt} has samples without evidence`);
      if (gh51BlockProgress(series, validity) !== 'continue') break;
      let result;
      if (await exists(marker)) result = interruptedAttempt(plan, series, attempt);
      else {
        if (stopped || started >= attemptLimit) break;
        await write(marker, JSON.stringify({attempt, series: series.cache, timestamp: now()}) + '\n');
        started++;
        result = await runAttempt(plan, series, attempt, context);
      }
      const evidence = JSON.stringify({...result.evidence, publicCheck: publicCheck ? {applied: true, findings: 0} : {applied: false}}) + '\n';
      if (publicCheck) {
        const findings = [...gh51PublicFindings(evidence, privacy), ...gh51PublicFindings(JSON.stringify(result.samples), privacy)];
        if (findings.length) throw new Error(`Formal evidence names a private path (${describeGh51Findings(findings)}); nothing was written`);
      }
      await writeGh51RawSamples(output, {planId, runId}, result.samples);
      await writeFile(processes, evidence, {flag: 'wx'});
      validity.push(result.evidence.blockValid);
      if (result.stop) { stopped = true; break; }
    }
    const progress = validity.length ? gh51BlockProgress(series, validity) : 'continue';
    results.push({cache: series.cache, warmup: series.warmup, status: stopped && progress === 'continue' ? 'stopped' : progress,
      attempts: validity.length, valid: validity.filter(Boolean).length, validity});
    if (stopped || progress === 'continue') {
      for (const rest of plan.series.slice(plan.series.indexOf(series) + 1)) results.push({cache: rest.cache, warmup: rest.warmup, status: 'not-started', attempts: 0, valid: 0, validity: []});
      break;
    }
  }
  return {runId, start: run.start, series: results};
}

import {lstat, mkdir, readFile, rename, rm, writeFile} from 'node:fs/promises';
import {join, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';
import {createHash} from 'node:crypto';
import {gh51BlockOrder, gh51BlockProgress, gh51SideCostCap, verifyGh51Registration, verifyGh51Thresholds, writeGh51RawSamples} from './phase2-benchmark.mjs';
import {gh51PilotIsolation, runGh51PilotJobBlock, runGh51PilotTreeBlock} from './gh51-pilot-process.mjs';
import {gh51JobRunnerPath, validateGh51Isolated} from './gh51-job-process.mjs';
import {checkGh51Fixed, collectorMismatch, gh51CollectorEnvironment, recheckGh51Fixed} from './gh51-pilot.mjs';
import {verifyGh51RegistrationEvidence} from './gh51-registration.mjs';
import {currentGh51Privacy, describeGh51Findings, gh51PublicFindings} from './gh51-public.mjs';
import {gh51WarmPilotRules} from './gh51-warm-pilot.mjs';
import {compareWrapperGroups} from '../runtimes/threejs/gh51-wrapper-compare.js';

// The mechanical validity rule a formal plan registers by name. An attempt is valid only if all of these hold; metric
// values are checked for being finite and non-negative, never compared:
// - every group's process ended `ok`, and its cleanup was confirmed: with the Windows job helper the job was drained
//   (`treeCleanup: confirmed`); on the process-group path the collector exited by itself (`collector-exited`), which does
//   not check for descendants left behind;
// - every collector output parses and names the plan's target and its group, and reports the series' warm-up count;
// - with a fixed section, every collector reports the fixed clean commit and browser;
// - every collector reports replayPass true and hasPixels true, and all groups report the same frameSha256;
// - every registered metric is a finite, non-negative number;
// - after the groups, the isolation record and (with a fixed section) the source, inputs and external files are unchanged.
export const gh51FormalValidityRule = 'gh51-formal-v1';
// GH-51 AC-3: read-ms + parse-ms of a collector output, the MorphUI groups' input read and parse. The manual group has no
// input and reports neither.
export const gh51SideCostMetric = 'read-parse-ms';

const expectedGroups = ['pass-off', 'pass-on', 'manual-optimized'];
const runnerPath = fileURLToPath(new URL('../runtimes/threejs/gh51-browser-runner.mjs', import.meta.url));
const isObject = value => value && typeof value === 'object' && !Array.isArray(value);
const onlyKeys = (value, keys) => isObject(value) && Object.keys(value).every(key => keys.includes(key));
const nonempty = value => typeof value === 'string' && value.trim().length > 0;

// GH-51 AC-11 AC-13 AC-15: what a formal plan must register before it runs.
export function verifyGh51FormalPlan(plan) {
  if (!isObject(plan) || plan.kind !== 'formal') throw new Error('Invalid formal plan kind');
  if (!onlyKeys(plan, ['kind', 'target', 'groups', 'commands', 'metrics', 'timeoutMs', 'series', 'validity', 'runs', 'comparisons', 'rationale', 'decision', 'conformance', 'fixed'])) throw new Error('Invalid formal plan fields');
  if (!onlyKeys(plan.target, ['engine', 'workload', 'stage']) || plan.target.engine !== 'threejs' ||
      !['wrappers', 'hud', 'inventory-24', 'inventory-100'].includes(plan.target.workload) || plan.target.stage !== 'display') throw new Error('Invalid formal target');
  if (!Array.isArray(plan.groups) || plan.groups.length !== 3 || expectedGroups.some(group => !plan.groups.includes(group))) throw new Error('Invalid formal groups');
  gh51BlockOrder(plan.groups, 0);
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
  // The collector has its own 120-second deadline; timeoutMs must cover the browser start and warm-up + 1 measurements.
  if (!Number.isSafeInteger(plan.timeoutMs) || plan.timeoutMs < 1 || plan.timeoutMs > 120000) throw new Error('Invalid formal timeout');
  if (!Array.isArray(plan.series) || !plan.series.length || plan.series.length > 2 ||
      new Set(plan.series.map(series => series?.cache)).size !== plan.series.length) throw new Error('Invalid formal series');
  for (const series of plan.series) {
    if (!onlyKeys(series, ['cache', 'warmup', 'validTarget', 'maxAttempts']) || !['cold', 'warm'].includes(series.cache) ||
        !Number.isSafeInteger(series.warmup) || (series.cache === 'cold' ? series.warmup !== 0 : series.warmup < 1 || series.warmup > 1000)) throw new Error('Invalid formal series');
    try { gh51BlockProgress(series, []); } catch { throw new Error('Invalid formal series'); }
    if (series.maxAttempts > 10000) throw new Error('Invalid formal series');
  }
  if (plan.validity !== gh51FormalValidityRule) throw new Error('Invalid formal validity rule');
  // GH-51 AC-18: the plan names each independent run, so a decision can tell a run left out from one never made.
  if (!onlyKeys(plan.runs, ['count', 'minIntervalMinutes', 'ids']) || !Number.isSafeInteger(plan.runs.count) || plan.runs.count < 2 ||
      !Number.isFinite(plan.runs.minIntervalMinutes) || plan.runs.minIntervalMinutes < 0 || !Array.isArray(plan.runs.ids) ||
      plan.runs.ids.length !== plan.runs.count || new Set(plan.runs.ids).size !== plan.runs.ids.length ||
      plan.runs.ids.some(id => typeof id !== 'string' || !/^formal-[A-Za-z0-9._-]+$/.test(id))) throw new Error('Invalid formal runs');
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
    // GH-51 AC-3 AC-11: every comparison states its side cost. A MorphUI candidate reads input, so it registers a cap on
    // the one side cost the summary can report, its input read and parse; the manual group reads none, so its side cost
    // is not applicable. The cap is the registered rule (p50 within gh51WarmPilotRules.sideCostCapMs), so it cannot be
    // set after seeing pilot or formal values. The cost is the first display's, so it is judged on the cold series in
    // every judged series; the other metrics stay judged per series.
    const cap = gh51SideCostCap(comparison);
    if (!Object.hasOwn(comparison, 'sideCost') || (comparison.candidate === 'manual-optimized' ? cap !== null :
        !cap || cap.metric !== gh51SideCostMetric || cap.unit !== 'ms' || cap.statistic !== 'p50' || cap.cap !== gh51WarmPilotRules.sideCostCapMs ||
        cap.cache !== 'cold' || !plan.series.some(series => series.cache === 'cold'))) throw new Error('Invalid formal side cost cap');
  }
  // GH-51 AC-13: the pilot evidence the warm-ups and the p95 sample size were chosen from, and the reasoning for each.
  const rationale = plan.rationale;
  if (!onlyKeys(rationale, ['pilot', 'warmup', 'p95']) || !Array.isArray(rationale.pilot) || !rationale.pilot.length ||
      rationale.pilot.some(item => !onlyKeys(item, ['ref', 'sha256']) || !nonempty(item.ref) || !/^[0-9a-f]{64}$/.test(item.sha256 ?? '')) ||
      !nonempty(rationale.warmup) || !nonempty(rationale.p95)) throw new Error('Invalid formal rationale');
  // GH-51 AC-13: the warm pilots seen before the warm-up policy was set (their results led to it) cannot be the basis of
  // the formal values; pilot-20261212w60 even holds the iteration-60 values the policy names.
  const seenPilots = /^docs\/benchmarks\/gh-51\/(pilot-20261212w(60)?\/|pilot-2026-12-12-warm(60)?\.json$)/;
  if (rationale.pilot.some(item => seenPilots.test(item.ref))) throw new Error('Formal rationale cites a warm pilot seen before the warm-up policy');
  // GH-51 AC-18: the decision names the TFM and host runtime the runs measure, every target the change affects, and the
  // series that are judged (each separately).
  const decisionTarget = value => onlyKeys(value, ['tfm', 'hostRuntime']) &&
    ['tfm', 'hostRuntime'].every(field => typeof value[field] === 'string' && value[field].trim() && value[field] === value[field].trim());
  const decision = plan.decision;
  if (!onlyKeys(decision, ['target', 'affectedTargets', 'series']) || !decisionTarget(decision.target) || !Array.isArray(decision.affectedTargets) ||
      !decision.affectedTargets.length || decision.affectedTargets.some(value => !decisionTarget(value)) ||
      !decision.affectedTargets.some(value => value.tfm === decision.target.tfm && value.hostRuntime === decision.target.hostRuntime) ||
      !Array.isArray(decision.series) || !decision.series.length || new Set(decision.series).size !== decision.series.length ||
      decision.series.some(cache => !plan.series.some(series => series.cache === cache))) throw new Error('Invalid formal decision');
  // Conformance is checked before the run and registered: passed (with its evidence), failed or unverified.
  const conformance = plan.conformance;
  if (!onlyKeys(conformance, ['status', 'evidence']) || !['passed', 'failed', 'unverified'].includes(conformance.status) || !Array.isArray(conformance.evidence) ||
      (conformance.status === 'passed' && !conformance.evidence.length) || conformance.evidence.some(item => !onlyKeys(item, ['ref', 'sha256']) ||
        typeof item.ref !== 'string' || !item.ref.trim() || !/^[0-9a-f]{64}$/.test(item.sha256 ?? ''))) throw new Error('Invalid formal conformance');
  return plan;
}

const exists = async path => { try { await lstat(path); return true; } catch (error) { if (error.code === 'ENOENT') return false; throw error; } };
const readJson = async path => JSON.parse(await readFile(path, 'utf8'));

// ADR 0005: a group whose process tree was not confirmed empty may leave a process behind, so nothing may run after it.
// The job helper confirms the drain; the process-group path confirms nothing after a failed exit.
function cleanupUnconfirmed(record, isolation) {
  if (record.status === 'not-run' || record.treeCleanup === 'unverified') return true;
  if (isolation.method === 'windows-job') return !['confirmed', 'not-started'].includes(record.treeCleanup);
  return record.status === 'exit-failed';
}

// GH-51 AC-13 AC-16: applies gh51-formal-v1 to one attempt's records. Pure: the runner calls it after the groups ran, and the
// summary calls it again on the evidence to confirm the recorded validity, samples and collector readiness. The process
// records must be the groups in the attempt's permutation order.
export function classifyGh51FormalAttempt(plan, series, attempt, {processRecords, isolation, isolationAfter, fixedAfter}) {
  const order = gh51BlockOrder(plan.groups, attempt);
  if (!Array.isArray(processRecords) || processRecords.length !== order.length || processRecords.some((record, i) => record?.group !== order[i])) {
    throw new Error('Process records do not follow the attempt order');
  }
  const invalidReasons = [];
  let cleanupStop = false;
  const outputs = processRecords.map(record => {
    if (cleanupUnconfirmed(record, isolation)) cleanupStop = true;
    if (record.status === 'not-run') {
      invalidReasons.push(`${record.group}: not run (${record.errorCode ?? 'unknown'})`);
      return {record, missing: `not run: ${record.errorCode ?? 'unknown'}`};
    }
    if (record.status !== 'ok') {
      invalidReasons.push(`${record.group}: process ${record.status}${cleanupUnconfirmed(record, isolation) ? ', cleanup not confirmed' : ''}`);
      return {record, failure: `process ${record.status}`};
    }
    if (cleanupUnconfirmed(record, isolation)) {
      invalidReasons.push(`${record.group}: process cleanup not confirmed`);
      return {record, failure: 'process cleanup not confirmed'};
    }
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
  if (isolationAfter !== 'unchanged') invalidReasons.push(`isolation ${isolationAfter}`);
  const environmentChanged = Boolean(fixedAfter) && (fixedAfter.source !== 'clean' || fixedAfter.inputs !== 'unchanged' || fixedAfter.external !== 'unchanged');
  if (plan.fixed && !fixedAfter) invalidReasons.push('fixed files not rechecked');
  if (environmentChanged) invalidReasons.push('fixed source, inputs or external files changed');
  const blockValid = invalidReasons.length === 0;
  const samples = [];
  for (const [position, {record, data, failure, missing}] of outputs.entries()) {
    for (const metric of plan.metrics) {
      const sample = {...plan.target, group: record.group, block: attempt, position, order, cache: series.cache, metric: metric.name, unit: metric.unit};
      const value = data?.metrics?.[metric.name];
      if (missing) samples.push({...sample, status: 'missing', value: null, reason: missing});
      else if (failure) samples.push({...sample, status: 'failed', value: null, reason: failure});
      else if (!blockValid) samples.push({...sample, status: 'excluded', value, reason: `attempt invalid: ${invalidReasons.join('; ')}`});
      else samples.push({...sample, status: 'ok', value});
    }
  }
  // GH-51 AC-16: what each collector says about its own readiness and the checks it could not make.
  const collectors = outputs.map(({record, data}) => ({group: record.group, measurementReady: typeof data?.measurementReady === 'boolean' ? data.measurementReady : null,
    unverified: Array.isArray(data?.unverified) ? data.unverified : null}));
  const stop = cleanupStop ? 'process cleanup not confirmed' : environmentChanged ? 'fixed source, inputs or external files changed' : null;
  return {order, blockValid, invalidReasons, samples, collectors, readiness: attemptReadiness(plan, outputs, collectors, blockValid), stop};
}

// GH-51 AC-9 AC-16: whether a valid attempt's outputs may be used for measurement. Readiness is kept apart from validity
// (gh51-formal-v1 does not change). For wrappers, some conformance items (the wrapper identity, sibling order, geometry
// and clip) are confirmed only by comparing groups, so compareWrapperGroups runs on the attempt's three outputs and must
// pass. For the other workloads every collector must report measurementReady true on its own. An invalid attempt is
// never ready.
function attemptReadiness(plan, outputs, collectors, blockValid) {
  if (plan.target.workload === 'wrappers') {
    let status = 'not-compared', unverified = [];
    if (outputs.every(x => x.data)) {
      try { ({status, unverified} = compareWrapperGroups(outputs.map(x => x.data))); }
      catch { status = 'error'; }
    }
    return {method: 'compareWrapperGroups', ready: blockValid && status === 'pass', status, unverified};
  }
  const ready = collectors.every(x => x.measurementReady === true);
  return {method: 'collectors', ready: blockValid && ready, status: ready ? 'pass' : 'defer',
    unverified: [...new Set(collectors.flatMap(x => x.unverified ?? ['unspecified']))].sort()};
}

// One attempt of one series: every group once in the attempt's permutation order.
async function runAttempt(plan, series, attempt, context, isolation) {
  const runBlock = context.blockRunner ?? (isolation.method === 'windows-job' ? runGh51PilotJobBlock : runGh51PilotTreeBlock);
  const processRecords = await runBlock(plan.groups, attempt, context.commands(series), {cwd: context.cwd, timeoutMs: plan.timeoutMs, maxBytes: 1048576, env: context.node.env});
  let isolationAfter;
  try { isolationAfter = JSON.stringify(await context.isolationProbe()) === JSON.stringify(isolation) ? 'unchanged' : 'changed'; }
  catch { isolationAfter = 'unverified'; }
  const fixedAfter = plan.fixed ? await context.fixedProbe.recheck(plan.fixed) : null;
  const {order, blockValid, invalidReasons, samples, collectors, readiness, stop} = classifyGh51FormalAttempt(plan, series, attempt, {processRecords, isolation, isolationAfter, fixedAfter});
  return {evidence: {formal: true, series: series.cache, warmup: series.warmup, attempt, order, blockValid, invalidReasons,
    validity: plan.validity, isolation, isolationAfter, fixedAfter, collectors, readiness, processRecords, endedAt: context.now()}, samples, stop};
}

// An attempt without results: recorded as interrupted and invalid, never run again. Its groups are missing.
function interruptedAttempt(plan, series, attempt, reason, now) {
  const order = gh51BlockOrder(plan.groups, attempt);
  const samples = order.flatMap((group, position) => plan.metrics.map(metric => ({...plan.target, group, block: attempt, position, order,
    cache: series.cache, metric: metric.name, unit: metric.unit, status: 'missing', value: null, reason})));
  return {evidence: {formal: true, series: series.cache, warmup: series.warmup, attempt, order, blockValid: false, interrupted: true,
    invalidReasons: [reason], validity: plan.validity, processRecords: [], endedAt: now()}, samples, stop: null};
}

// A private path found after the groups ran: the attempt is kept as invalid without the records that hold it.
function withheldAttempt(plan, series, attempt, findings, now) {
  const order = gh51BlockOrder(plan.groups, attempt);
  const reason = `public check failed: ${describeGh51Findings(findings)}`;
  const samples = order.flatMap((group, position) => plan.metrics.map(metric => ({...plan.target, group, block: attempt, position, order,
    cache: series.cache, metric: metric.name, unit: metric.unit, status: 'failed', value: null, reason})));
  return {evidence: {formal: true, series: series.cache, warmup: series.warmup, attempt, order, blockValid: false, withheld: true,
    invalidReasons: [reason], validity: plan.validity, processRecords: [], endedAt: now()}, samples, stop: 'public check failed'};
}

// GH-51 AC-13 AC-14 AC-15 AC-16: runs or resumes one registered formal run in `outputDir`. Series run in the order the
// plan lists them; each runs attempts in permutation order until gh51BlockProgress says complete or defer, deciding
// validity only with the registered rule. `attemptLimit` caps the attempts this invocation starts, so a run can stop and
// resume. The run's start (plan ID and UTC time; `start` when given, as the CLI authenticates with it first) is written
// once, before the first attempt, and kept on resume. One invocation at a time holds `run.lock`. A stop (cleanup not
// confirmed, fixed files changed, a private path in the evidence) is written to `run.stopped.json` and ends the run for
// good. `blockRunner` and `fixedProbe` replace the process and fixed-file checks in tests.
export async function runGh51FormalRun({planBytes, freeze, runId, cwd, outputDir, registration = null, requireFixed = false, publicCheck = false,
  privacy = currentGh51Privacy(), isolationProbe = gh51PilotIsolation, attemptLimit = Infinity, start = null, now = () => new Date().toISOString(),
  blockRunner = null, fixedProbe = {check: checkGh51Fixed, recheck: recheckGh51Fixed}}) {
  if (typeof runId !== 'string' || !/^formal-[A-Za-z0-9._-]+$/.test(runId)) throw new Error('Invalid formal run ID');
  const planId = createHash('sha256').update(planBytes).digest('hex');
  const runFile = join(outputDir, 'run.json');
  let run;
  const runExisted = await exists(runFile);
  if (runExisted) {
    run = await readJson(runFile);
    if (run.runId !== runId) throw new Error('Output directory belongs to another run');
    if (run.start?.planId !== planId) throw new Error('Output directory belongs to another plan');
  } else run = {runId, start: start ?? {planId, timestamp: now()}};
  const plan = verifyGh51FormalPlan(verifyGh51Registration(planBytes, freeze, run.start));
  if (!plan.runs.ids.includes(runId)) throw new Error(`Run ${runId} is not registered in the plan`);
  if (registration) await verifyGh51RegistrationEvidence(planBytes, freeze, run.start, registration);
  if (requireFixed && !plan.fixed) throw new Error('Formal plan has no fixed section');
  for (const group of plan.groups) {
    const key = path => { const value = resolve(cwd, path); return process.platform === 'win32' ? value.toLowerCase() : value; };
    if (key(plan.commands[group].args[0]) !== key(runnerPath) || key(plan.commands[group].file) !== key(process.execPath)) throw new Error('Invalid formal collector command');
  }
  const node = gh51CollectorEnvironment();
  const fixed = plan.fixed ? await fixedProbe.check(plan.fixed, cwd, plan) : {applied: false};
  const check = (text, what) => {
    if (!publicCheck) return;
    const findings = gh51PublicFindings(text, privacy);
    if (findings.length) throw new Error(`${what} names a private path (${describeGh51Findings(findings)}); nothing was written for it`);
  };
  const write = async (path, text) => { check(text, 'Formal evidence'); await writeFile(path, text, {flag: 'wx'}); };
  await mkdir(outputDir, {recursive: true});
  const lockFile = join(outputDir, 'run.lock');
  try { await writeFile(lockFile, JSON.stringify({pid: process.pid, startedAt: now()}) + '\n', {flag: 'wx'}); }
  catch (error) {
    if (error.code !== 'EEXIST') throw error;
    let holder = null;
    try { holder = JSON.parse(await readFile(lockFile, 'utf8')); } catch {}
    let state = 'unknown';
    if (Number.isSafeInteger(holder?.pid) && holder.pid > 0) {
      try { process.kill(holder.pid, 0); state = 'a process with that PID is running on this host'; }
      catch (probe) { state = probe.code === 'EPERM' ? 'a process with that PID is running on this host' : 'no process with that PID runs on this host'; }
    }
    throw new Error(`Output directory is locked by another invocation (run.lock, PID ${holder?.pid ?? 'unknown'}, started ${holder?.startedAt ?? 'unknown'}; ${state}). ` +
      'Remove the lock only after confirming that invocation has ended');
  }
  try {
    // Another invocation may have started the run between the first read and the lock; its start is the run's start.
    if (!runExisted && await exists(runFile)) throw new Error('run.json appeared while this invocation started; call it again');
    if (!await exists(runFile)) {
      await write(runFile, JSON.stringify({...run, registration: registration ? {authenticated: true, ...registration} : {authenticated: false}, fixed, node: node.record,
        publicCheck: publicCheck ? {applied: true} : {applied: false}}) + '\n');
    }
    const stopFile = join(outputDir, 'run.stopped.json');
    let stopped = await exists(stopFile) ? await readJson(stopFile) : null;
    // The collector takes the workload and the series' warm-up count after the registered arguments.
    const commands = series => Object.fromEntries(plan.groups.map(group => [group, {file: plan.commands[group].file,
      args: [...plan.commands[group].args, plan.target.workload, String(series.warmup)]}]));
    const context = {cwd, node, isolationProbe, blockRunner, fixedProbe, commands, now};
    let started = 0;
    const results = [];
    for (const series of plan.series) {
      const validity = [];
      for (let attempt = 0; ; attempt++) {
        const name = `${series.cache}-${attempt}`;
        const base = join(outputDir, name);
        const output = base + '.jsonl', processes = output + '.processes.json', marker = base + '.started.json';
        if (await exists(processes)) {
          let evidence;
          try { evidence = await readJson(processes); } catch { throw new Error(`Attempt evidence ${name} is not valid JSON`); }
          if (evidence?.formal !== true || evidence.series !== series.cache || evidence.attempt !== attempt || typeof evidence.blockValid !== 'boolean') {
            throw new Error(`Attempt evidence ${name} does not belong to this attempt`);
          }
          let header;
          try { header = JSON.parse((await readFile(output, 'utf8')).split('\n', 1)[0]); } catch { throw new Error(`Attempt evidence ${name} has no readable samples`); }
          if (header?.planId !== planId || header.runId !== runId) throw new Error(`Attempt samples ${name} belong to another run; evidence refused`);
          validity.push(evidence.blockValid);
          // The evidence names the stop, so a stop file lost before it was written is written again.
          if (typeof evidence.stop === 'string' && !stopped) {
            stopped = {reason: evidence.stop, series: series.cache, attempt, timestamp: now(), restoredFromEvidence: true};
            await write(stopFile, JSON.stringify(stopped) + '\n');
          }
          continue;
        }
        if (gh51BlockProgress(series, validity) !== 'continue' || stopped) break;
        let result;
        if (await exists(output)) {
          // Samples without evidence: the invocation ended between the two files. The samples are kept aside.
          if (await exists(output + '.orphaned')) throw new Error(`Attempt ${name} has samples without evidence and an earlier orphaned file`);
          await rename(output, output + '.orphaned');
          result = interruptedAttempt(plan, series, attempt, 'attempt interrupted before its evidence was written', now);
        } else if (await exists(marker)) result = interruptedAttempt(plan, series, attempt, 'attempt interrupted before its results were written', now);
        else {
          if (started >= attemptLimit) break;
          // Everything that can fail for a fixed cause happens before the start marker, so it does not use up an attempt.
          const isolation = await isolationProbe();
          check(JSON.stringify(isolation), 'Isolation record');
          if (!blockRunner && isolation.method === 'windows-job') {
            for (const command of Object.values(commands(series))) validateGh51Isolated(gh51JobRunnerPath, command, {cwd, timeoutMs: plan.timeoutMs, maxBytes: 1048576, env: node.env});
          }
          await write(marker, JSON.stringify({attempt, series: series.cache, warmup: series.warmup, order: gh51BlockOrder(plan.groups, attempt), timestamp: now()}) + '\n');
          started++;
          result = await runAttempt(plan, series, attempt, context, isolation);
        }
        const text = result => JSON.stringify({...result.evidence, stop: result.stop ?? null, publicCheck: publicCheck ? {applied: true, findings: 0} : {applied: false}}) + '\n';
        if (publicCheck) {
          const findings = [...gh51PublicFindings(text(result), privacy), ...gh51PublicFindings(JSON.stringify(result.samples), privacy)];
          if (findings.length) result = withheldAttempt(plan, series, attempt, findings, now);
        }
        const evidence = text(result);
        check(evidence + JSON.stringify(result.samples), 'Formal evidence');
        await writeGh51RawSamples(output, {planId, runId}, result.samples);
        // The evidence appears at once (written aside, then renamed), so a readable evidence file is a complete one.
        await writeFile(processes + '.tmp', evidence);
        await rename(processes + '.tmp', processes);
        validity.push(result.evidence.blockValid);
        if (result.stop) {
          stopped = {reason: result.stop, series: series.cache, attempt, timestamp: now()};
          await write(stopFile, JSON.stringify(stopped) + '\n');
          break;
        }
      }
      const progress = validity.length ? gh51BlockProgress(series, validity) : 'continue';
      results.push({cache: series.cache, warmup: series.warmup, status: stopped && progress === 'continue' ? 'stopped' : progress,
        attempts: validity.length, valid: validity.filter(Boolean).length, validity});
      if (stopped || progress === 'continue') {
        for (const rest of plan.series.slice(plan.series.indexOf(series) + 1)) results.push({cache: rest.cache, warmup: rest.warmup, status: 'not-started', attempts: 0, valid: 0, validity: []});
        break;
      }
    }
    return {runId, start: run.start, stopped, series: results};
  } finally {
    await rm(lockFile, {force: true});
  }
}

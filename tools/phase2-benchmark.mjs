import {createHash} from 'node:crypto';
import {execFileSync, spawn} from 'node:child_process';
import {createReadStream, lstatSync, readFileSync} from 'node:fs';
import {writeFile} from 'node:fs/promises';
import {join, resolve} from 'node:path';
import {fileURLToPath} from 'node:url';

export function verifySource(root, commit) {
  if (typeof commit !== 'string' || !/^[a-f0-9]{40}$/.test(commit)) throw new Error('Invalid source commit');
  const paths = ['src', 'runtimes', 'tools', 'tests', 'games', 'playground', 'public-dsl',
    'global.json', '.gitattributes', ':(exclude)tests/**/TestResults/**'];
  const git = (...args) => execFileSync('git', args, {cwd: root, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe']});
  try {
    git('diff', '--quiet', commit, '--', ...paths);
    if (git('ls-files', '--others', '--exclude-standard', '--', ...paths).trim()) throw new Error('untracked source');
  } catch (error) { throw new Error(`Benchmark source differs from frozen commit: ${error.message}`); }
}

// Checks tracked and untracked Git state, not ignored build inputs or changes after this check.
export function verifyGh51CleanSource(root, commit) {
  if (typeof commit !== 'string' || !/^[a-f0-9]{40}$/.test(commit)) throw new Error('Invalid source commit');
  const env = Object.fromEntries(Object.entries(process.env).filter(([key]) => !key.toUpperCase().startsWith('GIT_')));
  const git = (...args) => execFileSync('git', args, {cwd: root, env, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe']});
  const head = git('rev-parse', '--verify', 'HEAD').trim();
  if (head !== commit) throw new Error('Source commit does not match HEAD');
  const flags = git('ls-files', '-v', '-z').split('\0').filter(Boolean);
  if (flags.some(entry => entry[0] === 'S' || /^[a-z]$/.test(entry[0]))) throw new Error('Source index flags hide changes');
  if (git('status', '--porcelain=v1', '-z', '--untracked-files=all', '--ignore-submodules=none').length) {
    throw new Error('Source worktree is not clean');
  }
}

// Checks declared files only; the caller must keep inputs immutable during and after verification.
async function inspectGh51Files(root, manifest) {
  if (!Array.isArray(manifest) || manifest.length === 0) throw new Error('Invalid file manifest');
  const base = resolve(root);
  const seen = new Set();
  const verified = [];
  for (const entry of manifest) {
    const path = entry?.path;
    if (typeof path !== 'string' || path.includes('\\') || path.includes(':') || path.includes('\0') ||
        path.split('/').some(part => !part || part === '.' || part === '..')) throw new Error('Invalid file path');
    if (typeof entry.sha256 !== 'string' || !/^[0-9a-f]{64}$/.test(entry.sha256)) throw new Error('Invalid file hash');
    const key = process.platform === 'win32' ? path.toLowerCase() : path;
    if (seen.has(key)) throw new Error('Duplicate file path');
    seen.add(key);
    let file = base;
    try {
      for (const part of path.split('/')) {
        file = join(file, part);
        if (lstatSync(file).isSymbolicLink()) throw new Error('Symbolic link');
      }
      if (!lstatSync(file).isFile()) throw new Error('Not a regular file');
      const hash = createHash('sha256');
      let bytes = 0;
      for await (const chunk of createReadStream(file)) {
        bytes += chunk.length;
        if (!Number.isSafeInteger(bytes)) throw new Error('File size exceeds safe integer range');
        hash.update(chunk);
      }
      const actual = hash.digest('hex');
      if (actual !== entry.sha256) throw new Error('File hash mismatch');
      verified.push({path, sha256: actual, bytes});
    } catch (error) {
      throw new Error('File verification failed: ' + path + ': ' + error.message);
    }
  }
  return verified;
}

export async function verifyGh51FileHashes(root, manifest) {
  return (await inspectGh51Files(root, manifest)).map(({path, sha256}) => ({path, sha256}));
}

export async function gh51ArtifactSizes(root, manifest) {
  if (!Array.isArray(manifest) || !manifest.length) throw new Error('Invalid artifact manifest');
  const unique = new Map();
  const roles = new Set();
  const entries = [];
  for (const entry of manifest) {
    if (!['stage', 'bundle'].includes(entry?.kind)) throw new Error('Invalid artifact kind');
    if (entry.kind === 'stage' && (typeof entry.stage !== 'string' || !entry.stage.trim())) throw new Error('Invalid artifact stage');
    if (entry.kind === 'bundle' && Object.hasOwn(entry, 'stage')) throw new Error('Invalid artifact stage');
    if (Object.keys(entry).some(key => !['path', 'sha256', 'kind', ...(entry.kind === 'stage' ? ['stage'] : [])].includes(key))) throw new Error('Invalid artifact field');
    if (typeof entry.path !== 'string') throw new Error('Invalid file path');
    const key = process.platform === 'win32' ? entry.path.toLowerCase() : entry.path;
    const role = key + '\0' + entry.kind;
    if (roles.has(role)) throw new Error('Duplicate artifact role');
    roles.add(role);
    if (unique.has(key) && unique.get(key).sha256 !== entry.sha256) throw new Error('Conflicting file hash');
    if (!unique.has(key)) unique.set(key, {path: entry.path, sha256: entry.sha256});
    entries.push({path: entry.path, sha256: entry.sha256, kind: entry.kind, ...(entry.kind === 'stage' ? {stage: entry.stage} : {})});
  }
  const files = await inspectGh51Files(root, [...unique.values()]);
  const sizes = new Map(files.map(file => [process.platform === 'win32' ? file.path.toLowerCase() : file.path, file.bytes]));
  return entries.map(entry => ({...entry, bytes: sizes.get(process.platform === 'win32' ? entry.path.toLowerCase() : entry.path)}));
}

export function percentiles(values) {
  const sorted = values.toSorted((a, b) => a - b);
  const at = p => sorted[Math.ceil(p * sorted.length) - 1] ?? null;
  return {n: sorted.length, p50: at(0.5), p95: at(0.95)};
}

// Validates one comparison's threshold fields, not the complete registered plan.
export function verifyGh51Thresholds(comparison) {
  const nonempty = value => typeof value === 'string' && value.trim().length > 0;
  if (!comparison || !['pass', 'code', 'contract'].includes(comparison.kind) ||
      !nonempty(comparison.baseline) || !nonempty(comparison.candidate) || comparison.baseline === comparison.candidate) throw new Error('Invalid comparison');
  if (comparison.kind === 'contract' && !nonempty(comparison.stage)) throw new Error('Invalid contract stage');
  function metric(item) {
    if (!item || !nonempty(item.metric) || !nonempty(item.unit)) throw new Error('Invalid metric or unit');
    if (!['lower-is-better', 'higher-is-better'].includes(item.direction)) throw new Error('Invalid metric direction');
    if (!['none', 'baseline', 'candidate'].includes(item.denominator)) throw new Error('Invalid denominator');
    if (item.denominator === 'none') {
      if (item.thresholdUnit !== item.unit) throw new Error('Invalid threshold unit');
      if (Object.hasOwn(item, 'zeroDenominator')) throw new Error('Invalid zero denominator rule');
    } else {
      if (item.thresholdUnit !== '%') throw new Error('Invalid threshold unit');
      if (item.zeroDenominator !== 'defer') throw new Error('Invalid zero denominator rule');
    }
    if (!item.noise || !Number.isFinite(item.noise.value) || item.noise.value < 0 ||
        item.noise.unit !== item.thresholdUnit || !nonempty(item.noise.method)) throw new Error('Invalid noise boundary');
  }
  metric(comparison.primary);
  if (!nonempty(comparison.primary.workload)) throw new Error('Invalid primary workload');
  if (!Number.isFinite(comparison.primary.minimumGain) || comparison.primary.minimumGain < 0) throw new Error('Invalid minimum gain');
  if (!Number.isFinite(comparison.primary.maxRegression) || comparison.primary.maxRegression < 0) throw new Error('Invalid primary max regression');
  if (comparison.kind === 'contract') {
    if (comparison.primary.statistic !== 'p50') throw new Error('Invalid primary statistic');
  }
  if (!Array.isArray(comparison.guardrails) || !comparison.guardrails.length) throw new Error('Invalid guardrails');
  const names = new Set([comparison.primary.metric]);
  for (const guard of comparison.guardrails) {
    metric(guard);
    if (Object.hasOwn(guard, 'workload') && guard.workload !== comparison.primary.workload) throw new Error('Invalid guardrail workload');
    if (names.has(guard.metric)) throw new Error('Duplicate metric');
    names.add(guard.metric);
    if (!Number.isFinite(guard.maxRegression) || guard.maxRegression < 0) throw new Error('Invalid max regression');
    if (!['p50', 'p95'].includes(guard.statistic)) throw new Error('Invalid guardrail statistic');
  }
  // GH-51 AC-3 AC-11: an absolute cap on a side cost the candidate group pays (for MorphUI groups, input read and parse),
  // judged on the candidate's own values, not on a paired difference, with how the cap was set (`method`). The cap may
  // name the cache series whose values it is judged on (`cache`); without it, the judged series' own values are used. A
  // comparison whose candidate has no such cost states that instead: {status: 'not-applicable', reason}.
  if (Object.hasOwn(comparison, 'sideCost')) {
    const cap = comparison.sideCost;
    const keys = cap && typeof cap === 'object' ? Object.keys(cap) : [];
    const notApplicable = cap?.status === 'not-applicable' && keys.every(key => ['status', 'reason'].includes(key)) && nonempty(cap.reason);
    if (!notApplicable && (!cap || typeof cap !== 'object' || keys.some(key => !['metric', 'unit', 'group', 'statistic', 'cap', 'method', 'cache'].includes(key)) ||
        !nonempty(cap.metric) || !nonempty(cap.unit) || names.has(cap.metric) || cap.group !== comparison.candidate ||
        !['p50', 'p95'].includes(cap.statistic) || !Number.isFinite(cap.cap) || cap.cap < 0 || !nonempty(cap.method) ||
        (Object.hasOwn(cap, 'cache') && !nonempty(cap.cache)))) throw new Error('Invalid side cost cap');
  }
}

// The registered side-cost cap of a comparison, or null when there is none or it is stated as not applicable.
export function gh51SideCostCap(comparison) {
  const cap = comparison?.sideCost;
  return cap && cap.status !== 'not-applicable' ? cap : null;
}

// Summarizes one caller-supplied run and scope; registration and run provenance are separate checks.
export function gh51PairedSummary(header, config, samples) {
  if (!header || !/^[0-9a-f]{64}$/.test(header.planId ?? '') || typeof header.runId !== 'string' || !header.runId.trim()) throw new Error('Invalid summary header');
  const groups = config?.groups;
  gh51BlockOrder(groups, 0);
  if (!groups.includes(config.baseline) || !groups.includes(config.candidate) || config.baseline === config.candidate) throw new Error('Invalid comparison groups');
  if (!['lower-is-better', 'higher-is-better'].includes(config.direction)) throw new Error('Invalid comparison direction');
  if (!Number.isSafeInteger(config.attempts) || config.attempts < 1 || config.attempts > 100000 || !Array.isArray(samples)) throw new Error('Invalid attempts or samples');
  const fields = ['engine', 'workload', 'stage', 'cache', 'metric', 'unit'];
  const sampleFields = [...fields, 'group', 'block', 'position', 'order', 'status', 'value', 'reason', 'type'];
  if (!config.scope || fields.some(field => typeof config.scope[field] !== 'string' || !config.scope[field].trim())) throw new Error('Invalid summary scope');
  const blocks = new Map();
  for (const sample of samples) {
    if (!sample || fields.some(field => sample[field] !== config.scope[field])) throw new Error('Sample scope mismatch');
    if (Object.keys(sample).some(field => !sampleFields.includes(field)) || (Object.hasOwn(sample, 'type') && sample.type !== 'sample')) throw new Error('Invalid sample fields');
    if (!Number.isSafeInteger(sample.block) || sample.block < 0 || sample.block >= config.attempts || !groups.includes(sample.group)) throw new Error('Invalid sample block or group');
    const expected = gh51BlockOrder(groups, sample.block);
    if (!Array.isArray(sample.order) || sample.order.length !== expected.length ||
        expected.some((group, i) => sample.order[i] !== group) || sample.position !== expected.indexOf(sample.group)) throw new Error('Invalid sample order');
    if (!['ok', 'failed', 'missing', 'excluded', 'not-applicable'].includes(sample.status) ||
        (sample.status === 'ok' && !Number.isFinite(sample.value)) ||
        (sample.status !== 'ok' && (typeof sample.reason !== 'string' || !sample.reason.trim() ||
          (sample.value !== null && !(sample.status === 'excluded' && Number.isFinite(sample.value)))))) throw new Error('Invalid sample status or value');
    if (!blocks.has(sample.block)) blocks.set(sample.block, new Map());
    if (blocks.get(sample.block).has(sample.group)) throw new Error('Duplicate block group');
    blocks.get(sample.block).set(sample.group, sample);
  }
  const accepted = [];
  const excludedBlocks = [];
  const exclusionReasons = [];
  for (let block = 0; block < config.attempts; block++) {
    const rows = blocks.get(block);
    const issues = groups.flatMap(group => {
      const sample = rows?.get(group);
      if (!sample) return [{block, group, status: 'missing', reason: 'no sample recorded'}];
      if (sample.status !== 'ok') return [{block, group, status: sample.status, reason: sample.reason}];
      return [];
    });
    if (issues.length) { excludedBlocks.push(block); exclusionReasons.push(...issues); }
    else accepted.push(rows);
  }
  const summaries = Object.fromEntries(groups.map(group => [group, percentiles(accepted.map(rows => rows.get(group).value))]));
  const differences = accepted.map(rows => config.direction === 'lower-is-better'
    ? rows.get(config.baseline).value - rows.get(config.candidate).value
    : rows.get(config.candidate).value - rows.get(config.baseline).value);
  if (differences.some(value => !Number.isFinite(value))) throw new Error('Invalid paired difference');
  const difference = percentiles(differences);
  return {planId: header.planId, runId: header.runId, scope: {...config.scope}, baseline: config.baseline, candidate: config.candidate, direction: config.direction,
    attempts: config.attempts, excludedBlocks, excludedCount: excludedBlocks.length, exclusionReasons,
    missingnessBias: excludedBlocks.length ? 'possible' : 'not-assessed', groups: summaries, difference};
}

// Applies thresholds to supplied summaries only. It does not authenticate evidence or approve a change.
export function gh51CandidateDecision(plan, runs) {
  if (!plan || !/^[0-9a-f]{64}$/.test(plan.planId ?? '') || !Number.isSafeInteger(plan.validTarget) || plan.validTarget < 1 ||
      !Number.isSafeInteger(plan.requiredRuns) || plan.requiredRuns < 2 || !Array.isArray(runs) || runs.length > plan.requiredRuns) throw new Error('Invalid decision plan');
  const comparison = plan.comparison;
  verifyGh51Thresholds(comparison);
  gh51BlockOrder(plan.groups, 0);
  if (!plan.groups.includes(comparison.baseline) || !plan.groups.includes(comparison.candidate)) throw new Error('Invalid decision groups');
  const scopeFields = ['engine', 'workload', 'stage', 'cache', 'metric', 'unit'];
  if (!plan.scope || scopeFields.some(field => typeof plan.scope[field] !== 'string' || !plan.scope[field].trim()) ||
      plan.scope.workload !== comparison.primary.workload || plan.scope.metric !== comparison.primary.metric || plan.scope.unit !== comparison.primary.unit) throw new Error('Invalid decision scope');
  const validTarget = target => target && ['tfm', 'hostRuntime'].every(field => typeof target[field] === 'string' && target[field].trim() && target[field] === target[field].trim()) &&
    Object.keys(target).every(field => ['tfm', 'hostRuntime'].includes(field));
  const targetKey = target => JSON.stringify([target.tfm, target.hostRuntime]);
  if (!validTarget(plan.target) || !Array.isArray(plan.affectedTargets) || !plan.affectedTargets.length ||
      plan.affectedTargets.some(target => !validTarget(target))) throw new Error('Invalid decision target');
  const targetKeys = plan.affectedTargets.map(targetKey);
  if (new Set(targetKeys).size !== targetKeys.length || !targetKeys.includes(targetKey(plan.target))) throw new Error('Invalid affected targets');
  // GH-51 AC-18: a side-cost cap that names another series is judged against that series' valid target and attempt bound,
  // which the plan supplies as sideCostSeries ({cache, validTarget, maxAttempts}); no other plan carries one.
  const sideCap = gh51SideCostCap(comparison);
  const sideCache = sideCap?.cache ?? plan.scope.cache;
  const sideSeries = sideCache !== plan.scope.cache ? plan.sideCostSeries : null;
  if (sideCache !== plan.scope.cache ? !sideSeries || Object.keys(sideSeries).some(key => !['cache', 'validTarget', 'maxAttempts'].includes(key)) ||
      sideSeries.cache !== sideCache || !Number.isSafeInteger(sideSeries.validTarget) || sideSeries.validTarget < 1 ||
      !Number.isSafeInteger(sideSeries.maxAttempts) || sideSeries.maxAttempts < sideSeries.validTarget : Object.hasOwn(plan, 'sideCostSeries')) {
    throw new Error('Invalid side cost series');
  }
  const evidence = [];
  const evidenceRefs = new Set();
  const evidenceHashes = new Map();
  const seen = new Set();
  for (const run of runs) {
    const runId = run?.primary?.runId;
    if (typeof runId !== 'string' || !runId.trim() || seen.has(runId)) throw new Error('Invalid or duplicate run');
    seen.add(runId);
    if (!validTarget(run.target) || run.target.tfm !== plan.target.tfm || run.target.hostRuntime !== plan.target.hostRuntime) throw new Error('Run target mismatch');
    if (!Array.isArray(run.evidence) || !run.evidence.length) throw new Error('Missing run evidence');
    const files = run.evidence.map(file => {
      if (!file || typeof file.ref !== 'string' || !/^[0-9a-f]{64}$/.test(file.sha256 ?? '') ||
          Object.keys(file).some(key => !['ref', 'sha256'].includes(key))) throw new Error('Invalid evidence');
      let validRef = false;
      let normalizedRef = file.ref;
      if (file.ref.startsWith('https://')) {
        try {
          const url = new URL(file.ref);
          validRef = url.protocol === 'https:' && !url.username && !url.password;
          url.search = ''; url.hash = '';
          normalizedRef = url.href;
        } catch { /* invalid URL */ }
      } else {
        const parts = file.ref.split('/');
        validRef = file.ref.startsWith('docs/benchmarks/gh-51/') && parts.every(part => part && part !== '.' && part !== '..' && /^[A-Za-z0-9._-]+$/.test(part)) && file.ref.endsWith('.jsonl');
        if (process.platform === 'win32') normalizedRef = file.ref.toLowerCase();
      }
      if (!validRef || evidenceRefs.has(normalizedRef) || (evidenceHashes.has(file.sha256) && evidenceHashes.get(file.sha256) !== runId)) throw new Error('Invalid or duplicate evidence');
      evidenceRefs.add(normalizedRef);
      evidenceHashes.set(file.sha256, runId);
      return {ref: file.ref, sha256: file.sha256};
    });
    evidence.push({runId, files});
  }
  const measuredTargets = runs.length ? [{tfm: plan.target.tfm, hostRuntime: plan.target.hostRuntime}] : [];
  const unmeasuredTargets = plan.affectedTargets.filter(target => !measuredTargets.some(measured => targetKey(measured) === targetKey(target)))
    .map(target => ({tfm: target.tfm, hostRuntime: target.hostRuntime, decision: 'not-adopted'}));
  const result = (decision, reasons) => ({provisional: true, planId: plan.planId,
    target: {tfm: plan.target.tfm, hostRuntime: plan.target.hostRuntime}, measuredTargets, unmeasuredTargets, evidence, decision,
    reasons: unmeasuredTargets.length ? [...reasons, 'unmeasured-targets'] : reasons});
  if (comparison.kind === 'contract') return result('defer', ['contract-comparison-not-supported']);
  if ([comparison.primary, ...comparison.guardrails].some(item => item.denominator !== 'none')) return result('defer', ['relative-thresholds-not-supported']);
  let incomplete = runs.length < plan.requiredRuns || unmeasuredTargets.length > 0;
  let insufficientGain = false;
  let primaryRegression = false;
  let regression = false;
  let conformanceFailure = false;
  let sideCostExceeded = false;
  let sideCostUnmeasured = false;
  function checkSummary(summary, runId, metric, unit, direction) {
    if (!summary || summary.planId !== plan.planId || summary.runId !== runId || summary.baseline !== comparison.baseline ||
        summary.candidate !== comparison.candidate || summary.direction !== direction ||
        scopeFields.some(field => summary.scope?.[field] !== (field === 'metric' ? metric : field === 'unit' ? unit : plan.scope[field])) ||
        !summary.groups || Object.keys(summary.groups).length !== plan.groups.length || plan.groups.some(group => !Object.hasOwn(summary.groups, group))) throw new Error('Invalid summary scope');
    const stats = [summary.difference, ...plan.groups.map(group => summary.groups[group])];
    const n = summary.difference?.n;
    if (!Number.isSafeInteger(n) || n < 0 || !Number.isSafeInteger(summary.attempts) || summary.attempts < n ||
        !Array.isArray(summary.excludedBlocks) || summary.excludedBlocks.length !== summary.attempts - n ||
        stats.some(stat => !stat || stat.n !== n || (n === 0 ? stat.p50 !== null || stat.p95 !== null :
          !Number.isFinite(stat.p50) || !Number.isFinite(stat.p95) || stat.p50 > stat.p95))) throw new Error('Invalid summary statistics');
    return n;
  }
  for (const run of runs) {
    const runId = run?.primary?.runId;
    if (![true, false, null].includes(run.conformant)) throw new Error('Invalid conformance');
    if (run.conformant === false) conformanceFailure = true;
    if (run.conformant === null) incomplete = true;
    const n = checkSummary(run.primary, runId, comparison.primary.metric, comparison.primary.unit, comparison.primary.direction);
    if (n < plan.validTarget) incomplete = true;
    else {
      if (run.primary.difference.p50 < -comparison.primary.maxRegression) primaryRegression = true;
      if (!(run.primary.difference.p50 > comparison.primary.noise.value && run.primary.difference.p50 > comparison.primary.minimumGain)) insufficientGain = true;
    }
    if (!run.guards || Object.keys(run.guards).length !== comparison.guardrails.length) throw new Error('Invalid guard summaries');
    for (const guard of comparison.guardrails) {
      if (!Object.hasOwn(run.guards, guard.metric)) throw new Error('Missing guard summary');
      const direction = guard.direction === 'lower-is-better' ? 'higher-is-better' : 'lower-is-better';
      const summary = run.guards[guard.metric];
      const guardN = checkSummary(summary, runId, guard.metric, guard.unit, direction);
      if (guardN < plan.validTarget) incomplete = true;
      else if (summary.difference[guard.statistic] > guard.maxRegression) regression = true;
    }
    // GH-51 AC-3 AC-18: a run over the side-cost cap rejects; a run without the measurement, or with fewer values than the
    // valid target, defers.
    // The summary must name the plan, the run and the scope (engine, workload, stage, and the cap's series), and cannot
    // count more values than that series' attempts.
    const cap = gh51SideCostCap(comparison);
    if (!cap) {
      if (Object.hasOwn(run, 'sideCost')) throw new Error('Side cost measured without a registered cap');
    } else if (!run.sideCost) sideCostUnmeasured = true;
    else {
      const side = run.sideCost;
      const stats = side.stats;
      const scopeFields = ['engine', 'workload', 'stage', 'cache'];
      if (side.planId !== plan.planId || side.runId !== runId || !side.scope || Object.keys(side.scope).length !== scopeFields.length ||
          scopeFields.some(field => side.scope[field] !== (field === 'cache' ? sideCache : plan.scope[field])) ||
          side.group !== cap.group || side.metric !== cap.metric || side.unit !== cap.unit ||
          !stats || !Number.isSafeInteger(stats.n) || stats.n < 0 || stats.n > (sideSeries ? sideSeries.maxAttempts : run.primary.attempts) ||
          (stats.n === 0 ? stats.p50 !== null || stats.p95 !== null : !Number.isFinite(stats.p50) || !Number.isFinite(stats.p95) || stats.p50 > stats.p95)) {
        throw new Error('Invalid side cost summary');
      }
      if (stats.n < (sideSeries ? sideSeries.validTarget : plan.validTarget)) sideCostUnmeasured = true;
      else if (stats[cap.statistic] > cap.cap) sideCostExceeded = true;
    }
  }
  if (conformanceFailure || primaryRegression || regression || sideCostExceeded) return result('reject', [
    ...(conformanceFailure ? ['conformance-failed'] : []), ...(primaryRegression ? ['primary-regression'] : []), ...(regression ? ['guardrail-exceeded'] : []),
    ...(sideCostExceeded ? ['side-cost-exceeded'] : []),
  ]);
  if (incomplete || insufficientGain || sideCostUnmeasured) return result('defer', [
    ...(incomplete ? ['insufficient-evidence'] : []), ...(insufficientGain ? ['gain-below-threshold'] : []),
    ...(sideCostUnmeasured ? ['side-cost-unmeasured'] : []),
  ]);
  return result('adopt', ['thresholds-met']);
}

const gh51EnvironmentFields = [
  'os', 'cpu', 'gpu', 'driver', 'sdk', 'runtime', 'executionMode', 'tfm',
  'engine', 'browser', 'renderer', 'buildMode', 'resolution', 'dpr', 'font', 'vsync',
  'frameLimit', 'backgroundLoad', 'processCache', 'engineCache', 'osFileCache',
  'tieredCompilation', 'tieredPgo', 'readyToRun', 'gcMode', 'concurrentGc',
  'powerPlan', 'cpuClock', 'turbo', 'processPriority', 'affinity', 'unityBackend',
  'profiler', 'debugger', 'counterScope', 'tools',
];

// Only validates the record; actual values and applicability require independent verification.
export function gh51EnvironmentGaps(record) {
  if (!record || typeof record !== 'object' || Array.isArray(record)) throw new Error('Invalid environment record');
  const gaps = [];
  for (const field of gh51EnvironmentFields) {
    const item = Object.hasOwn(record, field) ? record[field] : null;
    const property = item?.status === 'observed' ? 'value' : 'reason';
    if (!item || !['observed', 'unobserved', 'not-applicable'].includes(item.status) ||
        typeof item[property] !== 'string' || !item[property].trim() ||
        Object.keys(item).some(key => key !== 'status' && key !== property) ||
        (property === 'reason' && !/[\p{L}\p{N}]/u.test(item.reason))) throw new Error('Invalid environment field: ' + field);
    if (field === 'profiler' && (item.status !== 'observed' || item.value !== 'not-attached')) throw new Error('Invalid environment field: profiler');
    if (field === 'debugger' && (item.status !== 'observed' || !['attached', 'not-attached'].includes(item.value))) throw new Error('Invalid environment field: debugger');
    if (item.status === 'unobserved') gaps.push(field);
  }
  return gaps;
}

// These helpers only produce a schedule and evaluate preclassified validity flags.
export function gh51BlockOrder(groups, blockIndex) {
  if (!Array.isArray(groups) || ![2, 3].includes(groups.length) ||
      groups.some(group => typeof group !== 'string' || !group.trim() || group !== group.trim()) || new Set(groups).size !== groups.length) {
    throw new Error('Invalid groups');
  }
  if (!Number.isSafeInteger(blockIndex) || blockIndex < 0) throw new Error('Invalid block index');
  const permutations = groups.flatMap((first, index) => {
    const rest = groups.filter((_, i) => i !== index);
    return rest.length === 1 ? [[first, rest[0]]] : [[first, ...rest], [first, ...rest.toReversed()]];
  });
  return permutations[blockIndex % permutations.length];
}

export function gh51BlockProgress(plan, validity) {
  if (!Number.isSafeInteger(plan?.validTarget) || !Number.isSafeInteger(plan?.maxAttempts) ||
      plan.validTarget < 1 || plan.maxAttempts < plan.validTarget) throw new Error('Invalid plan');
  if (!Array.isArray(validity) || validity.some(value => typeof value !== 'boolean')) throw new Error('Invalid validity flags');
  let valid = 0;
  for (let i = 0; i < validity.length; i++) {
    if (valid >= plan.validTarget || i >= plan.maxAttempts) throw new Error('Samples recorded after stop');
    if (validity[i]) valid++;
  }
  if (valid >= plan.validTarget) return 'complete';
  return validity.length >= plan.maxAttempts ? 'defer' : 'continue';
}

// The next index counts attempts, including invalid blocks, not valid samples.
export function gh51NextBlockOrder(groups, plan, validity) {
  if (gh51BlockProgress(plan, validity) !== 'continue') throw new Error('Cannot schedule after stop');
  return gh51BlockOrder(groups, validity.length);
}

// Probe only: this does not verify registration or produce measurement samples.
export async function runGh51ProbeBlock(groups, blockIndex, commands, options) {
  const order = gh51BlockOrder(groups, blockIndex);
  if (!commands || typeof commands !== 'object' || !options || typeof options.cwd !== 'string' || !options.cwd ||
      !Number.isSafeInteger(options.timeoutMs) || options.timeoutMs < 1 || options.timeoutMs > 120000 ||
      !Number.isSafeInteger(options.maxBytes) || options.maxBytes < 1 || options.maxBytes > 1048576) throw new Error('Invalid probe options');
  const specs = order.map(group => {
    const command = Object.hasOwn(commands, group) ? commands[group] : null;
    if (!command || typeof command.file !== 'string' || !command.file || command.file.includes('\0') ||
        !Array.isArray(command.args) || command.args.some(arg => typeof arg !== 'string' || arg.includes('\0'))) throw new Error('Invalid probe command: ' + group);
    return {group, file: command.file, args: [...command.args]};
  });
  async function run(spec) {
    return await new Promise(resolveResult => {
      let child;
      try {
        child = spawn(spec.file, spec.args, {cwd: options.cwd, shell: false, stdio: ['ignore', 'pipe', 'pipe']});
      } catch (error) {
        resolveResult({probe: true, group: spec.group, status: 'spawn-error', exitCode: null, signal: null,
          errorCode: error.code ?? 'unknown', stdoutBase64: '', stderrBase64: ''});
        return;
      }
      const chunks = {stdout: [], stderr: []};
      const lengths = {stdout: 0, stderr: 0};
      let forced = null;
      let errorCode = null;
      const stop = status => { if (!forced) { forced = status; child.kill(); } };
      const timer = setTimeout(() => stop('timeout'), options.timeoutMs);
      for (const stream of ['stdout', 'stderr']) child[stream].on('data', chunk => {
        const remaining = options.maxBytes - lengths[stream];
        if (remaining > 0) { const part = chunk.subarray(0, remaining); chunks[stream].push(part); lengths[stream] += part.length; }
        if (chunk.length > remaining) stop('output-limit');
      });
      child.on('error', error => { errorCode = error.code ?? 'unknown'; if (!forced) forced = 'spawn-error'; });
      child.on('close', (exitCode, signal) => {
        clearTimeout(timer);
        resolveResult({probe: true, group: spec.group, status: forced ?? (exitCode === 0 ? 'ok' : 'exit-failed'), exitCode, signal,
          errorCode, stdoutBase64: Buffer.concat(chunks.stdout).toString('base64'), stderrBase64: Buffer.concat(chunks.stderr).toString('base64')});
      });
    });
  }
  const records = [];
  for (const spec of specs) records.push(await run(spec));
  return records;
}

function encodeGh51RawSamples(header, samples) {
  const nonempty = value => typeof value === 'string' && value.trim().length > 0;
  if (!header || !/^[0-9a-f]{64}$/.test(header.planId ?? '') || !nonempty(header.runId) ||
      Object.keys(header).some(key => !['planId', 'runId'].includes(key))) throw new Error('Invalid raw header');
  if (!Array.isArray(samples) || !samples.length) throw new Error('Invalid raw samples');
  const fields = ['engine', 'workload', 'stage', 'group', 'block', 'position', 'order', 'cache', 'metric', 'unit', 'status', 'value', 'reason'];
  const lines = [JSON.stringify({type: 'header', planId: header.planId, runId: header.runId})];
  let size = Buffer.byteLength(lines[0], 'utf8') + 1;
  for (const sample of samples) {
    if (!sample || Object.keys(sample).some(key => !fields.includes(key))) throw new Error('Invalid sample fields');
    for (const field of ['engine', 'workload', 'stage', 'group', 'metric', 'unit']) {
      if (!nonempty(sample[field])) throw new Error('Invalid sample field: ' + field);
    }
    if (!Number.isSafeInteger(sample.block) || sample.block < 0 || !Number.isSafeInteger(sample.position) ||
        !Array.isArray(sample.order) || ![2, 3].includes(sample.order.length) ||
        sample.order.some(group => !nonempty(group)) || new Set(sample.order).size !== sample.order.length ||
        sample.position < 0 || sample.position >= sample.order.length || sample.order[sample.position] !== sample.group) throw new Error('Invalid sample order');
    if (!['cold', 'warm'].includes(sample.cache)) throw new Error('Invalid sample cache');
    if (!['ok', 'failed', 'missing', 'excluded', 'not-applicable'].includes(sample.status)) throw new Error('Invalid sample status');
    if (sample.status === 'ok') {
      if (!Number.isFinite(sample.value)) throw new Error('Invalid sample value');
      if (Object.hasOwn(sample, 'reason')) throw new Error('Invalid sample reason');
    } else {
      if (!nonempty(sample.reason)) throw new Error('Invalid sample reason');
      if (sample.value !== null && !(sample.status === 'excluded' && Number.isFinite(sample.value))) throw new Error('Invalid sample value');
    }
    const line = JSON.stringify({type: 'sample', ...sample});
    size += Buffer.byteLength(line, 'utf8') + 1;
    if (size > 16 * 1024 * 1024) throw new Error('Raw sample file exceeds size limit');
    lines.push(line);
  }
  return Buffer.from(lines.join('\n') + '\n', 'utf8');
}

// Writes provided records once; it does not collect measurements or prove registration.
export async function writeGh51RawSamples(output, header, samples) {
  await writeFile(output, encodeGh51RawSamples(header, samples), {flag: 'wx'});
}

// Reads one bounded file and checks its bytes and header, not the provenance of either.
export async function readGh51RawSamples(path, expected) {
  if (!expected || !/^[0-9a-f]{64}$/.test(expected.sha256 ?? '') ||
      !/^[0-9a-f]{64}$/.test(expected.planId ?? '') || typeof expected.runId !== 'string' || !expected.runId.trim()) throw new Error('Invalid expected raw evidence');
  const stat = lstatSync(path);
  if (stat.isSymbolicLink() || !stat.isFile()) throw new Error('Invalid raw file');
  const chunks = [];
  const hash = createHash('sha256');
  let size = 0;
  for await (const chunk of createReadStream(path)) {
    size += chunk.length;
    if (size > 16 * 1024 * 1024) throw new Error('Raw sample file exceeds size limit');
    hash.update(chunk);
    chunks.push(chunk);
  }
  if (hash.digest('hex') !== expected.sha256) throw new Error('Raw file hash mismatch');
  let records;
  const rawBytes = Buffer.concat(chunks);
  try {
    const text = new TextDecoder('utf-8', {fatal: true}).decode(rawBytes);
    if (!text.endsWith('\n')) throw new Error('Missing final newline');
    records = text.slice(0, -1).split('\n').map(line => JSON.parse(line));
  } catch { throw new Error('Invalid raw JSONL'); }
  if (records.length < 2 || records[0]?.type !== 'header' || records[0].planId !== expected.planId || records[0].runId !== expected.runId) throw new Error('Raw header mismatch');
  const {type: headerType, ...header} = records[0];
  const samples = records.slice(1).map(record => {
    if (!record || record.type !== 'sample') throw new Error('Invalid raw sample type');
    const {type, ...sample} = record;
    return sample;
  });
  if (!encodeGh51RawSamples(header, samples).equals(rawBytes)) throw new Error('Non-canonical raw JSONL');
  return {header, samples};
}

export function verifyEvidence(planBytes, freeze, run) {
  const planId = createHash('sha256').update(planBytes).digest('hex');
  if (freeze.planId !== planId || run.planId !== planId) throw new Error('Benchmark plan ID does not match');
  if (!(Date.parse(freeze.timestamp) < Date.parse(run.timestamp))) {
    throw new Error('The plan must be frozen before the run starts');
  }
  return JSON.parse(planBytes);
}

// Checks supplied metadata only; the reviewer must verify the original GitHub record and blob.
export function verifyGh51Registration(planBytes, freeze, start) {
  if (!(planBytes instanceof Uint8Array)) throw new TypeError('Plan must be exact bytes');
  const planId = createHash('sha256').update(planBytes).digest('hex');
  if (freeze?.planId !== planId || start?.planId !== planId) throw new Error('Benchmark plan ID does not match');
  if (!/^[0-9a-f]{40}$/.test(freeze.commit ?? '')) throw new Error('Invalid plan commit');
  let planUrl;
  let recordUrl;
  try { planUrl = new URL(freeze.planUrl); } catch { throw new Error('Invalid plan URL'); }
  try { recordUrl = new URL(freeze.recordUrl); } catch { throw new Error('Invalid record URL'); }
  const planPrefix = '/gze1206/morph-ui/blob/' + freeze.commit + '/docs/benchmarks/gh-51/';
  if (planUrl.origin !== 'https://github.com' || planUrl.username || planUrl.password || planUrl.search || planUrl.hash ||
      !planUrl.pathname.startsWith(planPrefix) || !/^[A-Za-z0-9._-]+\.json$/.test(planUrl.pathname.slice(planPrefix.length))) {
    throw new Error('Invalid plan URL');
  }
  if (recordUrl.origin !== 'https://github.com' || recordUrl.username || recordUrl.password || recordUrl.search ||
      !/^\/gze1206\/morph-ui\/pull\/[1-9][0-9]*$/.test(recordUrl.pathname) ||
      !/^#issuecomment-[1-9][0-9]*$/.test(recordUrl.hash)) throw new Error('Invalid record URL');
  function utc(value) {
    if (typeof value !== 'string' || !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{3})?Z$/.test(value)) throw new Error('Invalid UTC timestamp');
    const time = Date.parse(value);
    const canonical = value.includes('.') ? value : value.replace(/Z$/, '.000Z');
    if (!Number.isFinite(time) || new Date(time).toISOString() !== canonical) throw new Error('Invalid UTC timestamp');
    return time;
  }
  if (!(utc(freeze.timestamp) < utc(start.timestamp))) throw new Error('The plan must be frozen before the run starts');
  return JSON.parse(Buffer.from(planBytes).toString('utf8'));
}

export function summarize(planBytes, freeze, run, workload) {
  const fullPlan = verifyEvidence(planBytes, freeze, run);
  const plan = workload ? fullPlan.workloads[workload] : fullPlan;
  const active = workload ? run.workloads[workload] : run;
  const {groups, metric, minBlocks, noise, minGain} = plan;
  function paired(key) {
    return active.blocks.flatMap(({order, samples}) => {
      if (order.length !== groups.length || samples.length !== groups.length ||
          !groups.every(group => order.filter(item => item === group).length === 1)) return [];
      const values = groups.map(group => {
        const sample = samples[order.indexOf(group)];
        return sample.status && sample.status !== 'ok' ? undefined : sample.metrics?.[key];
      });
      return values.every(Number.isFinite) ? [values] : [];
    });
  }
  const off = groups.indexOf('pass-off');
  const on = groups.indexOf('pass-on');
  const complete = paired(metric);
  const gain = percentiles(complete.map(row => row[off] - row[on]));
  const costs = Object.fromEntries(Object.keys(plan.costLimits ?? {}).map(key => {
    return [key, percentiles(paired(key).map(row => row[on] - row[off]))];
  }));
  const overLimit = Object.entries(costs).some(([key, delta]) =>
    delta.n >= minBlocks && delta.p95 > plan.costLimits[key]);
  const costsReady = Object.values(costs).every(delta => delta.n >= minBlocks);
  let decision = 'defer';
  if (active.conformant === false || overLimit) decision = 'reject';
  else if (active.conformant === true && groups.includes('manual-optimized') && costsReady &&
      gain.n >= minBlocks && gain.p50 > Math.max(noise, minGain)) decision = 'adopt';
  return {
    groups: Object.fromEntries(groups.map((group, index) =>
      [group, percentiles(complete.map(row => row[index]))])),
    gain, costs, decision, excluded: active.blocks.length - complete.length,
  };
}

export function summarizeEditor(editor, expected) {
  for (const kind of ['declarations', 'diagnostics']) {
    for (const entry of expected[kind]) {
      if (!editor[kind].some(observed => observed.case === entry.case && observed.id === entry.id &&
          observed.field === entry.field && (kind === 'diagnostics' || observed.value === entry.value))) {
        throw new Error(`Missing Unity observation: ${entry.case} ${entry.id} ${entry.field}`);
      }
    }
  }
  const byCase = Map.groupBy(editor.samples, sample => sample.case);
  return Object.fromEntries([...byCase].map(([workload, samples]) => {
    const keys = ['importMs', 'cloneMs', 'nodes'];
    if (samples.some(sample => !keys.every(key => Number.isFinite(sample[key]) && sample[key] >= 0))) {
      throw new Error(`Unity samples are incomplete: ${workload}`);
    }
    return [workload, Object.fromEntries(keys.map(key => [key, percentiles(samples.map(sample => sample[key]))]))];
  }));
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const [planPath, freezePath, runPath] = process.argv.slice(2);
  const plan = readFileSync(planPath);
  const freeze = JSON.parse(readFileSync(freezePath));
  const run = JSON.parse(readFileSync(runPath));
  const summaries = Object.keys(run.workloads).map(key => [key, summarize(plan, freeze, run, key)]);
  const summary = Object.fromEntries(summaries);
  if (run.editor?.status === 'ok') {
    const replay = JSON.parse(readFileSync(new URL('../tests/fixtures/phase2/replay.json', import.meta.url)));
    summary.unity = summarizeEditor(run.editor, replay.targets.unity);
  }
  console.log(JSON.stringify(summary, null, 2));
}

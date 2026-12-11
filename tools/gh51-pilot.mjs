import {lstat, writeFile} from 'node:fs/promises';
import {resolve} from 'node:path';
import {fileURLToPath} from 'node:url';
import {gh51BlockOrder, verifyGh51Registration, writeGh51RawSamples} from './phase2-benchmark.mjs';
import {gh51PilotIsolation, runGh51PilotJobBlock, runGh51PilotTreeBlock} from './gh51-pilot-process.mjs';
import {verifyGh51RegistrationEvidence} from './gh51-registration.mjs';

// This connector is deliberately pilot-only. Registration metadata alone is not proof of a GitHub record: pass the
// evidence from authenticateGh51Registration as `registration`; without it the block records authenticated: false.
export async function runGh51PilotBlock({planBytes, freeze, start, runId, blockIndex, cwd, output, registration = null, isolationProbe = gh51PilotIsolation}) {
  const plan = verifyGh51Registration(planBytes, freeze, start);
  if (registration) await verifyGh51RegistrationEvidence(planBytes, freeze, start, registration);
  const registrationRecord = registration ? {authenticated: true, ...registration} : {authenticated: false};
  const order = gh51BlockOrder(plan.groups, blockIndex);
  const expectedGroups = ['pass-off', 'pass-on', 'manual-optimized'];
  if (plan.kind !== 'pilot' || plan.cache !== 'cold' || !runId?.startsWith('pilot-') || runId.length <= 6 ||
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
        !Array.isArray(command.args) || command.args.length !== 5 || command.args.some(x => typeof x !== 'string' || !x || x.includes('\0')) ||
        pathKey(command.args[0]) !== pathKey(runnerPath) || command.args[3] !== '-' || command.args[4] !== group ||
        command.args[1] !== first?.args?.[1] || command.args[2] !== first?.args?.[2]) throw new Error('Invalid pilot collector command');
  }
  const processOutput = output + '.processes.json';
  for (const path of [output, processOutput]) {
    try { await lstat(path); throw new Error('Pilot output already exists'); }
    catch (error) { if (error.code !== 'ENOENT') throw error; }
  }
  // ADR 0005: Windows groups run in a job; other platforms keep the process-group fallback.
  const isolation = await isolationProbe();
  const runBlock = isolation.method === 'windows-job' ? runGh51PilotJobBlock : runGh51PilotTreeBlock;
  const processRecords = await runBlock(plan.groups, blockIndex, plan.commands, {cwd, timeoutMs: plan.timeoutMs, maxBytes: 1048576});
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
    }
    for (const metric of plan.metrics) {
      const value = data?.metrics?.[metric.name];
      const sample = {...plan.target, group: processRecord.group,
        block: blockIndex, position, order, cache: 'cold', metric: metric.name, unit: metric.unit};
      if (failure) samples.push({...sample, status: 'failed', value: null, reason: failure});
      else if (!Number.isFinite(value) || value < 0) samples.push({...sample, status: 'missing', value: null, reason: 'pilot collector did not produce a valid metric'});
      else samples.push({...sample, status: 'excluded', value, reason: 'pilot sample; not a registered formal measurement'});
    }
  }
  // ADR 0005: the helper must be the same after the block as before it, or the record may not describe what ran.
  let isolationAfter;
  try { isolationAfter = JSON.stringify(await isolationProbe()) === JSON.stringify(isolation) ? 'unchanged' : 'changed'; }
  catch { isolationAfter = 'unverified'; }
  const blockValid = false; // Pilot samples cannot count toward the formal target.
  const processesComplete = processRecords.every(record => record.status === 'ok') && samples.every(sample => sample.status === 'excluded') &&
    isolationAfter === 'unchanged';
  await writeFile(processOutput, JSON.stringify({pilot: true, freeze, start, registration: registrationRecord, runId, blockIndex, blockValid, processesComplete, isolation, isolationAfter, processRecords}) + '\n', {flag: 'wx'});
  await writeGh51RawSamples(output, {planId: start.planId, runId}, samples);
  return {pilot: true, blockValid, processesComplete, order, processOutput, isolation, isolationAfter, processRecords, samples};
}

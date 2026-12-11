import {lstat, writeFile} from 'node:fs/promises';
import {gh51BlockOrder, runGh51ProbeBlock, verifyGh51Registration, writeGh51RawSamples} from './phase2-benchmark.mjs';

// This connector is deliberately pilot-only. Registration metadata is not proof of a GitHub record.
export async function runGh51PilotBlock({planBytes, freeze, start, runId, blockIndex, cwd, output}) {
  const plan = verifyGh51Registration(planBytes, freeze, start);
  const order = gh51BlockOrder(plan.groups, blockIndex);
  const expectedGroups = ['pass-off', 'pass-on', 'manual-optimized'];
  if (plan.kind !== 'pilot' || plan.cache !== 'cold' || !runId?.startsWith('pilot-') || runId.length <= 6 ||
      plan.groups.length !== 3 || expectedGroups.some(group => !plan.groups.includes(group)) ||
      !Array.isArray(plan.metrics) || !plan.metrics.length || plan.metrics.some(metric =>
        !metric || typeof metric.name !== 'string' || !metric.name.trim() || metric.unit !== 'ms') ||
      new Set(plan.metrics.map(metric => metric.name)).size !== plan.metrics.length) throw new Error('Invalid pilot plan');
  const processOutput = output + '.processes.json';
  for (const path of [output, processOutput]) {
    try { await lstat(path); throw new Error('Pilot output already exists'); }
    catch (error) { if (error.code !== 'ENOENT') throw error; }
  }
  const processRecords = await runGh51ProbeBlock(plan.groups, blockIndex, plan.commands,
    {cwd, timeoutMs: plan.timeoutMs, maxBytes: 1048576});
  const samples = [];
  for (const [position, processRecord] of processRecords.entries()) {
    let data, failure;
    if (processRecord.status !== 'ok') failure = `pilot process ${processRecord.status}`;
    else {
      try {
        data = JSON.parse(Buffer.from(processRecord.stdoutBase64, 'base64').toString('utf8'));
        if (data.group !== processRecord.group || !data.metrics || typeof data.metrics !== 'object') throw new Error('group or metrics mismatch');
      } catch { failure = 'invalid pilot collector output'; }
    }
    for (const metric of plan.metrics) {
      const value = data?.metrics?.[metric.name];
      const sample = {engine: 'threejs', workload: 'wrappers', stage: 'display', group: processRecord.group,
        block: blockIndex, position, order, cache: 'cold', metric: metric.name, unit: metric.unit};
      if (failure) samples.push({...sample, status: 'failed', value: null, reason: failure});
      else if (!Number.isFinite(value) || value < 0) samples.push({...sample, status: 'missing', value: null, reason: 'pilot collector did not produce a valid metric'});
      else samples.push({...sample, status: 'excluded', value, reason: 'pilot sample; not a registered formal measurement'});
    }
  }
  await writeFile(processOutput, JSON.stringify({pilot: true, freeze, start, runId, blockIndex, processRecords}) + '\n', {flag: 'wx'});
  await writeGh51RawSamples(output, {planId: start.planId, runId}, samples);
  return {pilot: true, order, processOutput, processRecords, samples};
}

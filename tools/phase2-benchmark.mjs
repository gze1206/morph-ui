import {createHash} from 'node:crypto';
import {readFileSync} from 'node:fs';
import {resolve} from 'node:path';
import {fileURLToPath} from 'node:url';

export function percentiles(values) {
  const sorted = values.toSorted((a, b) => a - b);
  const at = p => sorted[Math.ceil(p * sorted.length) - 1] ?? null;
  return {n: sorted.length, p50: at(0.5), p95: at(0.95)};
}

export function verifyEvidence(planBytes, freeze, run) {
  const planId = createHash('sha256').update(planBytes).digest('hex');
  if (freeze.planId !== planId || run.planId !== planId) throw new Error('Benchmark plan ID does not match');
  if (!(Date.parse(freeze.timestamp) < Date.parse(run.timestamp))) {
    throw new Error('The plan must be frozen before the run starts');
  }
  return JSON.parse(planBytes);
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

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const [planPath, freezePath, runPath] = process.argv.slice(2);
  const plan = readFileSync(planPath);
  const freeze = JSON.parse(readFileSync(freezePath));
  const run = JSON.parse(readFileSync(runPath));
  const summaries = Object.keys(run.workloads).map(key => [key, summarize(plan, freeze, run, key)]);
  console.log(JSON.stringify(Object.fromEntries(summaries), null, 2));
}

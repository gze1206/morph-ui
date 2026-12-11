import test from 'node:test';
import assert from 'node:assert/strict';
import * as benchmark from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-12: environment record requires explicit observations or reasons', () => {
  const names = ['os', 'cpu', 'gpu', 'driver', 'sdk', 'runtime', 'executionMode', 'tfm',
    'engine', 'browser', 'renderer', 'buildMode', 'resolution', 'dpr', 'font', 'vsync',
    'frameLimit', 'backgroundLoad', 'processCache', 'engineCache', 'osFileCache',
    'tieredCompilation', 'tieredPgo', 'readyToRun', 'gcMode', 'concurrentGc',
    'powerPlan', 'cpuClock', 'turbo', 'processPriority', 'affinity', 'unityBackend',
    'profiler', 'debugger', 'counterScope'];
  const record = Object.fromEntries(names.map(name => [name, {status: 'observed', value: 'recorded'}]));
  record.gpu = {status: 'unobserved', reason: 'not available'};
  record.unityBackend = {status: 'not-applicable', reason: 'non-Unity host'};
  assert.deepEqual(benchmark.gh51EnvironmentGaps(record), ['gpu']);
  const missing = {...record};
  delete missing.runtime;
  assert.throws(() => benchmark.gh51EnvironmentGaps(missing), /runtime/i);
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, gpu: {status: 'unobserved', reason: ' '}}), /gpu/i);
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, cpu: {status: 'observed', value: ''}}), /cpu/i);
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, sdk: {status: 'unknown'}}), /sdk/i);
});

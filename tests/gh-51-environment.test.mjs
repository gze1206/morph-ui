import test from 'node:test';
import assert from 'node:assert/strict';
import * as benchmark from '../tools/phase2-benchmark.mjs';

test('GH-51 AC-12: environment record requires explicit observations or reasons', () => {
  const names = ['os', 'cpu', 'gpu', 'driver', 'sdk', 'runtime', 'executionMode', 'tfm',
    'engine', 'browser', 'renderer', 'buildMode', 'resolution', 'dpr', 'font', 'vsync',
    'frameLimit', 'backgroundLoad', 'processCache', 'engineCache', 'osFileCache',
    'tieredCompilation', 'tieredPgo', 'readyToRun', 'gcMode', 'concurrentGc',
    'powerPlan', 'cpuClock', 'turbo', 'processPriority', 'affinity', 'unityBackend',
    'profiler', 'debugger', 'counterScope', 'tools'];
  const record = Object.fromEntries(names.map(name => [name, {status: 'observed', value: 'recorded'}]));
  record.gpu = {status: 'unobserved', reason: 'not available'};
  record.unityBackend = {status: 'not-applicable', reason: 'non-Unity host'};
  record.profiler = {status: 'observed', value: 'not-attached'};
  record.debugger = {status: 'observed', value: 'not-attached'};
  assert.deepEqual(benchmark.gh51EnvironmentGaps(record), ['gpu']);
  for (const name of names) {
    const missing = {...record};
    delete missing[name];
    assert.throws(() => benchmark.gh51EnvironmentGaps(missing), new RegExp(name, 'i'));
  }
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, gpu: {status: 'unobserved', reason: ' '}}), /gpu/i);
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, gpu: {status: 'unobserved', reason: '-'}}), /gpu/i);
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, gpu: {status: 'unobserved', reason: '\u200b'}}), /gpu/i);
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, cpu: {status: 'observed', value: ''}}), /cpu/i);
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, sdk: {status: 'unknown'}}), /sdk/i);
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, profiler: {status: 'unobserved', reason: 'unknown'}}), /profiler/i);
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, profiler: {status: 'observed', value: 'attached'}}), /profiler/i);
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, debugger: {status: 'not-applicable', reason: 'unknown'}}), /debugger/i);
  assert.deepEqual(benchmark.gh51EnvironmentGaps({...record, debugger: {status: 'observed', value: 'attached'}}), ['gpu']);
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, gpu: {status: 'unobserved', reason: 'missing', value: 'GPU'}}), /gpu/i);
  assert.throws(() => benchmark.gh51EnvironmentGaps({...record, cpu: {status: 'observed', value: 'CPU', reason: 'other'}}), /cpu/i);
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {collectThreeWorkloads} from './gh51-collector.js';

const readFrom = docs => async workload => JSON.stringify(docs[workload === 'inventory-24' ? 'inventory24' : 'inventory100']);

// GH-51 AC-2: records real workload operations separately, including invalid replacement.
test('collector records inventory, HUD replay and replacement operations', async () => {
  const calls = [];
  const makeHost = initial => ({
    prepare(doc) { calls.push(['prepare', doc.id, initial]); },
    async waitForAssets() { await Promise.resolve(); calls.push(['assets-settled']); return {pending: 0, failures: 0}; },
    draw() { calls.push(['draw']); },
    counts() { return {nodes: 4, draws: 2}; },
    update(patch) { calls.push(['update', patch.hp]); },
    replace(doc) { calls.push(['replace', doc.id]); return doc.id === 'invalid' ? {accepted: false, reason: 'invalid'} : {accepted: true}; },
    dispose() { calls.push(['dispose']); },
  });
  let tick = 0;
  const docs = {inventory24: {id: '24'}, inventory100: {id: '100'}, hud: {id: 'hud'}, before: {id: 'before'}, after: {id: 'after'}, invalid: {id: 'invalid'}};
  const report = await collectThreeWorkloads({docs, readFirstDisplay: readFrom(docs), initialStates: {inventory24: {sortLabel: 'Name'}, inventory100: {sortLabel: 'Quantity'}}, timerResolutionMs: 2, hudPatches: [{hp: 75}, {hp: 30}], makeHost, now: () => ++tick});
  assert.deepEqual(report.map(x => x.workload), ['inventory-24', 'inventory-100', 'hud-update', 'hud-update', 'replace-valid', 'replace-invalid']);
  assert.deepEqual(report.slice(2, 4).map(x => x.metrics['update-cpu-ms']), [1, 1]);
  assert.equal(report[2].belowTimerResolution['update-cpu-ms'], true);
  assert.deepEqual(calls[0], ['prepare', '24', {sortLabel: 'Name'}]);
  assert.deepEqual(calls.find(x => x[1] === '100'), ['prepare', '100', {sortLabel: 'Quantity'}]);
  assert.equal(report.at(-1).accepted, false);
  assert.equal(report.at(-1).metrics['frame-ms'], null);
  assert.equal(report.at(-1).missing['frame-ms'], 'not-applicable');
  assert.equal(report.at(-2).accepted, true);
  assert.equal(calls.filter(x => x[0] === 'dispose').length, 4);
  assert.deepEqual(calls.filter(x => x[0] === 'update').map(x => x[1]), [75, 30]);
  for (const [index, call] of calls.entries()) if (call[0] === 'draw') assert.equal(calls[index - 1][0], 'assets-settled');
});

test('GH-51 AC-2: preparation includes asset settlement and update CPU excludes it', async () => {
  let time = 0;
  const makeHost = () => ({
    prepare() {}, async waitForAssets() { time += 5; return {pending: 0, failures: 0}; },
    draw() { time += 2; }, counts() { return {nodes: 1, draws: 1}; },
    update() { time += 1; }, replace(doc) { time += 1; return {accepted: doc.valid}; }, dispose() {},
  });
  const docs = {inventory24: {}, inventory100: {}, hud: {}, before: {}, after: {valid: true}, invalid: {valid: false}};
  const records = await collectThreeWorkloads({docs, readFirstDisplay: readFrom(docs), hudPatches: [{}], makeHost, now: () => time});
  assert.equal(records[0].metrics['prepare-ms'], 5);
  assert.equal(records[0].metrics['first-draw-ms'], 7);
  assert.equal(records[2].metrics['update-cpu-ms'], 1);
  assert.equal(records[2].metrics['frame-ms'], 2);
});

test('GH-51 AC-2: asset wait time is recorded apart from preparation and frames', async () => {
  let time = 0;
  const makeHost = () => ({
    prepare() { time += 3; }, async waitForAssets() { time += 5; return {pending: 0, failures: 0}; },
    draw() { time += 2; }, counts() { return {nodes: 1, draws: 1}; },
    update() { time += 1; }, replace(doc) { time += 1; return {accepted: doc.valid}; }, dispose() {},
  });
  const docs = {inventory24: {}, inventory100: {}, hud: {}, before: {}, after: {valid: true}, invalid: {valid: false}};
  const records = await collectThreeWorkloads({docs, readFirstDisplay: readFrom(docs), hudPatches: [{}], makeHost, now: () => time});
  assert.equal(records[0].metrics['prepare-ms'], 8);
  assert.equal(records[0].metrics['asset-wait-ms'], 5);
  assert.equal(records[2].metrics['asset-wait-ms'], 5);
  assert.equal(records[3].workload, 'replace-valid');
  assert.equal(records[3].metrics['asset-wait-ms'], 5);
  assert.equal(records[4].metrics['asset-wait-ms'], undefined);
});

test('GH-51 AC-2: a failed asset wait disposes the current host', async () => {
  let disposed = 0;
  const makeHost = () => ({prepare() {}, async waitForAssets() { throw new Error('asset load timeout'); }, dispose() { disposed++; }});
  await assert.rejects(collectThreeWorkloads({docs: {inventory24: {}}, readFirstDisplay: readFrom({inventory24: {}}), hudPatches: [], makeHost}), /asset load timeout/);
  assert.equal(disposed, 1);
});

test('GH-51 AC-2: first display preparation starts at the fixture read and records read and parse', async () => {
  let time = 0;
  const reads = [];
  const makeHost = () => ({
    prepare(doc) { reads.push(['prepare', doc.id]); time += 3; }, async waitForAssets() { time += 5; return {pending: 0, failures: 0}; },
    draw() { time += 2; }, counts() { return {nodes: 1, draws: 1}; },
    update() { time += 1; }, replace(doc) { time += 1; return {accepted: doc.valid}; }, dispose() {},
  });
  const docs = {hud: {}, before: {}, after: {valid: true}, invalid: {valid: false}};
  const readFirstDisplay = async workload => { reads.push(['read', workload]); time += 4; return JSON.stringify({id: workload}); };
  const records = await collectThreeWorkloads({docs, readFirstDisplay, hudPatches: [{}], makeHost, now: () => time});
  assert.deepEqual(reads.slice(0, 4), [['read', 'inventory-24'], ['prepare', 'inventory-24'], ['read', 'inventory-100'], ['prepare', 'inventory-100']]);
  assert.equal(records[0].metrics['read-ms'], 4);
  assert.equal(records[0].metrics['parse-ms'], 0);
  assert.equal(records[0].metrics['build-ms'], 3);
  assert.equal(records[0].metrics['asset-wait-ms'], 5);
  assert.equal(records[0].metrics['prepare-ms'], 12);
  assert.equal(records[0].metrics['first-draw-ms'], 14);
  assert.equal(records[0].metrics['frame-ms'], 2);
});

test('GH-51 AC-2: first display records its start point and frame intervals meet exactly', async () => {
  let time = 0;
  const now = () => ++time;
  const makeHost = () => ({
    prepare() {}, async waitForAssets() { return {pending: 0, failures: 0}; },
    draw() {}, counts() { return {nodes: 1, draws: 1}; },
    update() {}, replace(doc) { return {accepted: doc.valid}; }, dispose() {},
  });
  const docs = {hud: {}, before: {}, after: {valid: true}, invalid: {valid: false}};
  const records = await collectThreeWorkloads({docs, readFirstDisplay: async () => '{}', hudPatches: [{}], makeHost, now});
  for (const record of records.slice(0, 2)) {
    const m = record.metrics;
    assert.equal(record.prepareStart, 'fixture-read');
    assert.equal(m['first-draw-ms'], m['prepare-ms'] + m['frame-ms']);
    assert.equal(m['prepare-ms'], m['read-ms'] + m['parse-ms'] + m['build-ms'] + m['asset-wait-ms']);
  }
});

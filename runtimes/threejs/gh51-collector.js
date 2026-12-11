// The caller supplies a reader for the recorded first displays, already loaded
// HUD and replacement documents, and a host implementation.
// This collects individual operations; it does not register a measurement plan.
export async function collectThreeWorkloads({docs, readFirstDisplay, initialStates = {}, timerResolutionMs, hudPatches, replacementState, makeHost, now = () => performance.now()}) {
  const records = [];
  const elapsed = action => { const start = now(); const value = action(); return {value, ms: now() - start}; };
  // Recorded first displays start at the fixture read; the sub-intervals and frame share boundaries.
  const first = async (host, read) => {
    const start = now();
    const text = await read();
    const received = now();
    const doc = JSON.parse(text);
    const parsed = now();
    host.prepare(doc);
    const waitStart = now();
    const assetSettlement = await host.waitForAssets();
    const prepared = now();
    host.draw();
    const drawn = now();
    return {prepareStart: 'fixture-read', metrics: {'prepare-ms': prepared - start, 'read-ms': received - start, 'parse-ms': parsed - received,
      'build-ms': waitStart - parsed, 'asset-wait-ms': prepared - waitStart, 'first-draw-ms': drawn - start, 'frame-ms': drawn - prepared, ...host.counts()}, assetSettlement};
  };
  // HUD and replacement first displays are setup for later steps and record no interval.
  const setup = async (host, doc) => { host.prepare(doc); await host.waitForAssets(); host.draw(); };
  const settle = async host => { const start = now(); const assetSettlement = await host.waitForAssets(); return {assetSettlement, waitMs: now() - start}; };
  const missing = {'allocated-bytes': 'browser allocation is not exposed by this collector', 'peak-memory-bytes': 'browser peak memory is not exposed by this collector'};
  for (const [workload, initial] of [['inventory-24', initialStates.inventory24], ['inventory-100', initialStates.inventory100]]) {
    const host = makeHost(initial ?? {}, workload);
    try { records.push({workload, initialState: initial ?? {}, ...await first(host, () => readFirstDisplay(workload)), missing: {...missing}}); }
    finally { host.dispose(); }
  }
  {
    const host = makeHost({}, 'hud');
    try {
      await setup(host, docs.hud);
      for (const patch of hudPatches) {
        const update = elapsed(() => host.update(patch));
        const {assetSettlement, waitMs} = await settle(host);
        const frame = elapsed(() => host.draw());
        records.push({workload: 'hud-update', patch, assetSettlement, metrics: {'update-cpu-ms': update.ms, 'asset-wait-ms': waitMs, 'frame-ms': frame.ms, ...host.counts()}, missing: {...missing}});
      }
    } finally { host.dispose(); }
  }
  {
    const host = makeHost({}, 'replacement');
    try {
      await setup(host, docs.before);
      if (replacementState) { host.update(replacementState); await host.waitForAssets(); }
      const valid = elapsed(() => host.replace(docs.after));
      const {assetSettlement, waitMs} = await settle(host);
      const frame = elapsed(() => host.draw());
      records.push({workload: 'replace-valid', accepted: valid.value.accepted, assetSettlement, metrics: {'update-cpu-ms': valid.ms, 'asset-wait-ms': waitMs, 'frame-ms': frame.ms, ...host.counts()}, missing: {...missing}});
      const invalid = elapsed(() => host.replace(docs.invalid));
      records.push({workload: 'replace-invalid', accepted: invalid.value.accepted, reason: invalid.value.reason, metrics: {'update-cpu-ms': invalid.ms, 'frame-ms': null}, missing: {...missing, 'frame-ms': 'not-applicable'}});
    } finally { host.dispose(); }
  }
  return records.map(record => ({...record, belowTimerResolution: Object.fromEntries(
    Object.entries(record.metrics).filter(([key, value]) => key.endsWith('-ms') && typeof value === 'number')
      .map(([key, value]) => [key, timerResolutionMs == null ? null : value < timerResolutionMs]))}));
}

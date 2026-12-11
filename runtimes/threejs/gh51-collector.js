// The caller supplies a reader for the recorded first displays, already loaded
// HUD and replacement documents, and a host implementation.
// This collects individual operations; it does not register a measurement plan.
export async function collectThreeWorkloads({docs, readFirstDisplay, initialStates = {}, timerResolutionMs, hudPatches, replacementState, makeHost, now = () => performance.now()}) {
  const records = [];
  const elapsed = action => { const start = now(); const value = action(); return {value, ms: now() - start}; };
  const first = async (host, source) => {
    const start = now();
    const loaded = typeof source === 'function';
    const text = loaded ? await source() : null;
    const read = now();
    const doc = loaded ? JSON.parse(text) : source;
    const parsed = now();
    host.prepare(doc);
    const waitStart = now();
    const assetSettlement = await host.waitForAssets();
    const prepared = now();
    const frame = elapsed(() => host.draw());
    const firstDraw = now() - start;
    const input = loaded ? {'read-ms': read - start, 'parse-ms': parsed - read} : {};
    return {metrics: {'prepare-ms': prepared - start, ...input, 'build-ms': waitStart - parsed, 'asset-wait-ms': prepared - waitStart, 'first-draw-ms': firstDraw, 'frame-ms': frame.ms, ...host.counts()}, assetSettlement};
  };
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
      await first(host, docs.hud);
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
      await first(host, docs.before);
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

// The caller supplies already loaded fixture documents and a host implementation.
// This collects individual operations; it does not register a measurement plan.
export async function collectThreeWorkloads({docs, initialStates = {}, timerResolutionMs, hudPatches, replacementState, makeHost, now = () => performance.now()}) {
  const records = [];
  const elapsed = action => { const start = now(); const value = action(); return {value, ms: now() - start}; };
  const first = (host, doc) => {
    const start = now();
    const prep = elapsed(() => host.prepare(doc));
    const frame = elapsed(() => host.draw());
    const firstDraw = now() - start;
    return { 'prepare-ms': prep.ms, 'first-draw-ms': firstDraw, 'frame-ms': frame.ms, ...host.counts() };
  };
  const missing = {'allocated-bytes': 'browser allocation is not exposed by this collector', 'peak-memory-bytes': 'browser peak memory is not exposed by this collector'};
  for (const [workload, doc, initial] of [['inventory-24', docs.inventory24, initialStates.inventory24], ['inventory-100', docs.inventory100, initialStates.inventory100]]) {
    const host = makeHost(initial ?? {});
    try { records.push({workload, initialState: initial ?? {}, metrics: first(host, doc), missing: {...missing}}); }
    finally { host.dispose(); }
  }
  {
    const host = makeHost();
    try {
      first(host, docs.hud);
      for (const patch of hudPatches) {
        const update = elapsed(() => host.update(patch));
        const frame = elapsed(() => host.draw());
        records.push({workload: 'hud-update', patch, metrics: {'update-cpu-ms': update.ms, 'frame-ms': frame.ms, ...host.counts()}, missing: {...missing}});
      }
    } finally { host.dispose(); }
  }
  {
    const host = makeHost();
    try {
      first(host, docs.before);
      if (replacementState) host.update(replacementState);
      const valid = elapsed(() => host.replace(docs.after));
      const frame = elapsed(() => host.draw());
      records.push({workload: 'replace-valid', accepted: valid.value.accepted, metrics: {'update-cpu-ms': valid.ms, 'frame-ms': frame.ms, ...host.counts()}, missing: {...missing}});
      const invalid = elapsed(() => host.replace(docs.invalid));
      records.push({workload: 'replace-invalid', accepted: invalid.value.accepted, reason: invalid.value.reason, metrics: {'update-cpu-ms': invalid.ms, 'frame-ms': null}, missing: {...missing, 'frame-ms': 'not-applicable'}});
    } finally { host.dispose(); }
  }
  return records.map(record => ({...record, belowTimerResolution: Object.fromEntries(
    Object.entries(record.metrics).filter(([key, value]) => key.endsWith('-ms') && typeof value === 'number')
      .map(([key, value]) => [key, timerResolutionMs == null ? null : value < timerResolutionMs]))}));
}

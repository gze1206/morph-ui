export function assetBaseForWorkload(workload) {
  return workload === 'replacement' ? '/games/assets/' : '/runtimes/';
}

export function createAssetScope(tracker, diagnostics, expected) {
  let outcomeOffset = tracker.snapshot().outcomes.length, diagnosticOffset = 0;
  return async function waitForAssets() {
    const state = await tracker.wait();
    const outcomes = state.outcomes.slice(outcomeOffset);
    const scopedDiagnostics = diagnostics.slice(diagnosticOffset).map(item => ({...item,
      expected: expected.some(allowed => allowed.id === item.id && allowed.url === item.url)}));
    outcomeOffset = state.outcomes.length;
    diagnosticOffset = diagnostics.length;
    const matched = new Map();
    for (const item of scopedDiagnostics) matched.set(item.url, (matched.get(item.url) ?? 0) + 1);
    let unmatchedFailures = 0;
    for (const item of outcomes.filter(item => item.status === 'failed')) {
      const count = matched.get(item.url) ?? 0;
      if (count) matched.set(item.url, count - 1); else unmatchedFailures++;
    }
    return {pending: state.pending, failures: outcomes.filter(item => item.status === 'failed').length,
      unexpectedFailures: unmatchedFailures + scopedDiagnostics.filter(item => !item.expected).length,
      outcomes, diagnostics: scopedDiagnostics};
  };
}

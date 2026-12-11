export function compareWrapperGroups(records) {
  const expected = ['pass-off', 'pass-on', 'manual-optimized'];
  if (!Array.isArray(records) || records.length !== 3 || expected.some(group => records.filter(x => x.group === group).length !== 1)) {
    throw new Error('Expected three groups exactly once.');
  }
  const baseline = records.find(x => x.group === 'pass-off');
  const sha256 = value => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);
  const switchFor = {'pass-off': false, 'pass-on': true, 'manual-optimized': null};
  const checks = {
    provenance: /^(?:[a-f0-9]{40}|[a-f0-9]{64})$/.test(baseline.sourceCommit ?? '') &&
      ['artifactSha256', 'fixtureSha256', 'replaySha256'].every(key => sha256(baseline[key])) &&
      records.every(x => x.sourceClean === true && x.sourceCommit === baseline.sourceCommit &&
        x.flattenStaticWrappers === switchFor[x.group] &&
        ['artifactSha256', 'fixtureSha256', 'replaySha256'].every(key => x[key] === baseline[key])),
    frame: /^[a-f0-9]{64}$/.test(baseline.frameSha256) && records.every(x => x.hasPixels === true && x.frameSha256 === baseline.frameSha256),
    events: Array.isArray(baseline.events) && baseline.events.length > 0 && records.every(x => JSON.stringify(x.events) === JSON.stringify(baseline.events)),
    hidden: records.every(x => x.visibleAfterHide === false),
    replay: records.every(x => x.replayPass === true),
    // prepare-ms is only comparable when every group starts it at the same point.
    intervals: typeof baseline.prepareStart === 'string' && records.every(x => x.prepareStart === baseline.prepareStart),
    // Input read and parse belong to the MorphUI groups only; the manual group must state why it has none.
    inputCost: records.every(x => x.group === 'manual-optimized'
      ? ['read-ms', 'parse-ms'].every(key => x.metrics?.[key] === undefined && typeof x.missing?.[key] === 'string' && x.missing[key].startsWith('not-applicable'))
      : ['read-ms', 'parse-ms'].every(key => Number.isFinite(x.metrics?.[key]))),
    logical: Array.isArray(baseline.logical?.initial) && baseline.logical.initial.length > 0 && Array.isArray(baseline.logical?.hidden) &&
      baseline.logical.hidden.length === baseline.logical.initial.length && baseline.logical.hidden.every(x => x.visible === false) &&
      records.every(x => JSON.stringify(x.logical) === JSON.stringify(baseline.logical)),
  };
  const unverified = [...new Set(records.flatMap(x => x.unverified ?? ['unspecified']))].sort();
  return {checks, unverified, status: Object.values(checks).every(Boolean) ? (unverified.length ? 'defer' : 'pass') : 'fail'};
}

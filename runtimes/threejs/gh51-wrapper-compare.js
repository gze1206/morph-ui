export function compareWrapperGroups(records) {
  const expected = ['pass-off', 'pass-on', 'manual-optimized'];
  if (!Array.isArray(records) || records.length !== 3 || expected.some(group => records.filter(x => x.group === group).length !== 1)) {
    throw new Error('Expected three groups exactly once.');
  }
  const baseline = records.find(x => x.group === 'pass-off');
  const sha256 = value => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);
  const inputKeys = ['read-ms', 'parse-ms'];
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
    // Input read and parse belong to the MorphUI groups only; the manual group states why they do not apply.
    // Not applicable is kept apart from missing, which raw samples count as a gap.
    inputCost: records.every(x => x.missing?.['read-ms'] === undefined && x.missing?.['parse-ms'] === undefined && (x.group === 'manual-optimized'
      ? inputKeys.every(key => x.metrics?.[key] === undefined && typeof x.notApplicable?.[key] === 'string' && x.notApplicable[key].length > 0)
      : inputKeys.every(key => Number.isFinite(x.metrics?.[key]) && x.metrics[key] >= 0))),
    logical: Array.isArray(baseline.logical?.initial) && baseline.logical.initial.length > 0 && Array.isArray(baseline.logical?.hidden) &&
      baseline.logical.hidden.length === baseline.logical.initial.length && baseline.logical.hidden.every(x => x.visible === false) &&
      records.every(x => JSON.stringify(x.logical) === JSON.stringify(baseline.logical)),
  };
  const unverified = [...new Set(records.flatMap(x => x.unverified ?? ['unspecified']))].sort();
  // prepare-ms starts at object construction, so the MorphUI groups' read and parse are side costs. They are reported with
  // the result, alone and added to prepare-ms, for the MorphUI against manual comparison (neutral between pass-off and pass-on).
  const value = x => Number.isFinite(x) ? x : null;
  const inputCosts = Object.fromEntries(records.map(x => {
    const read = value(x.metrics?.['read-ms']), parse = value(x.metrics?.['parse-ms']), prepare = value(x.metrics?.['prepare-ms']);
    const excluded = inputKeys.filter(key => typeof x.notApplicable?.[key] === 'string');
    const total = prepare === null ? null : prepare + (excluded.includes('read-ms') ? 0 : read ?? NaN) + (excluded.includes('parse-ms') ? 0 : parse ?? NaN);
    return [x.group, {'read-ms': read, 'parse-ms': parse, 'prepare-with-input-ms': value(total), ...(excluded.length ? {notApplicable: excluded} : {})}];
  }));
  return {checks, inputCosts, unverified, status: Object.values(checks).every(Boolean) ? (unverified.length ? 'defer' : 'pass') : 'fail'};
}

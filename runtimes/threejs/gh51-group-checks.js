// Checks shared by the GH-51 three-group comparisons (wrappers, HUD).
export const groupNames = ['pass-off', 'pass-on', 'manual-optimized'];
const inputKeys = ['read-ms', 'parse-ms'];
const sha256 = value => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);

export function requireThreeGroups(records) {
  if (!Array.isArray(records) || records.length !== 3 || groupNames.some(group => records.filter(x => x.group === group).length !== 1)) {
    throw new Error('Expected three groups exactly once.');
  }
  return records.find(x => x.group === 'pass-off');
}

// Same clean commit, artifacts and inputs; only the pass switch differs, and the manual group has none.
export function provenanceCheck(records, baseline) {
  const switchFor = {'pass-off': false, 'pass-on': true, 'manual-optimized': null};
  return /^(?:[a-f0-9]{40}|[a-f0-9]{64})$/.test(baseline.sourceCommit ?? '') &&
    ['artifactSha256', 'fixtureSha256', 'replaySha256'].every(key => sha256(baseline[key])) &&
    records.every(x => x.sourceClean === true && x.sourceCommit === baseline.sourceCommit &&
      x.flattenStaticWrappers === switchFor[x.group] &&
      ['artifactSha256', 'fixtureSha256', 'replaySha256'].every(key => x[key] === baseline[key]));
}

// Input read and parse belong to the MorphUI groups only; the manual group states why they do not apply.
// Not applicable is kept apart from missing, which raw samples count as a gap.
export function inputCostCheck(records) {
  return records.every(x => x.missing?.['read-ms'] === undefined && x.missing?.['parse-ms'] === undefined && (x.group === 'manual-optimized'
    ? inputKeys.every(key => x.metrics?.[key] === undefined && typeof x.notApplicable?.[key] === 'string' && x.notApplicable[key].length > 0)
    : inputKeys.every(key => Number.isFinite(x.metrics?.[key]) && x.metrics[key] >= 0)));
}

// prepare-ms starts at object construction, so the MorphUI groups' read and parse are side costs. They are reported with
// the result, alone and added to prepare-ms, for the MorphUI against manual comparison (neutral between pass-off and pass-on).
export function inputCostSummary(records) {
  const value = x => Number.isFinite(x) ? x : null;
  return Object.fromEntries(records.map(x => {
    const read = value(x.metrics?.['read-ms']), parse = value(x.metrics?.['parse-ms']), prepare = value(x.metrics?.['prepare-ms']);
    const excluded = inputKeys.filter(key => typeof x.notApplicable?.[key] === 'string');
    const total = prepare === null ? null : prepare + (excluded.includes('read-ms') ? 0 : read ?? NaN) + (excluded.includes('parse-ms') ? 0 : parse ?? NaN);
    return [x.group, {'read-ms': read, 'parse-ms': parse, 'prepare-with-input-ms': value(total), ...(excluded.length ? {notApplicable: excluded} : {})}];
  }));
}

// A check is true (checked and passed), null (not checked: nothing recorded) or anything else (failed). The comparison
// passes only when every check is true and nothing is left unverified; `cleared` items were confirmed by a passing check.
export function verdict(checks, records, cleared = []) {
  const unverified = [...new Set(records.flatMap(x => x.unverified ?? ['unspecified']))].filter(item => !cleared.includes(item)).sort();
  const values = Object.values(checks);
  const status = values.some(value => value !== true && value !== null) ? 'fail' : values.includes(null) || unverified.length ? 'defer' : 'pass';
  return {unverified, status};
}

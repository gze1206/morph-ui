import {requireThreeGroups, provenanceCheck, inputCostCheck, inputCostSummary, verdict} from './gh51-group-checks.js';

// An item is either checked from what every group recorded, or, when no group recorded it, listed as unverified by every
// group (the comparison then defers). A record from only some groups fails.
function checkedOrUnverified(records, item, recorded, check) {
  const present = records.filter(recorded);
  if (present.length === records.length) return check();
  return present.length === 0 && records.every(x => (x.unverified ?? []).includes(item));
}

export function compareWrapperGroups(records) {
  const baseline = requireThreeGroups(records);
  const morph = records.filter(x => x.group !== 'manual-optimized');
  const manual = records.find(x => x.group === 'manual-optimized');
  const checks = {
    provenance: provenanceCheck(records, baseline),
    frame: /^[a-f0-9]{64}$/.test(baseline.frameSha256) && records.every(x => x.hasPixels === true && x.frameSha256 === baseline.frameSha256),
    events: Array.isArray(baseline.events) && baseline.events.length > 0 && records.every(x => JSON.stringify(x.events) === JSON.stringify(baseline.events)),
    hidden: records.every(x => x.visibleAfterHide === false),
    replay: records.every(x => x.replayPass === true),
    // prepare-ms is only comparable when every group starts it at the same point.
    intervals: typeof baseline.prepareStart === 'string' && records.every(x => x.prepareStart === baseline.prepareStart),
    inputCost: inputCostCheck(records),
    logical: Array.isArray(baseline.logical?.initial) && baseline.logical.initial.length > 0 && Array.isArray(baseline.logical?.hidden) &&
      baseline.logical.hidden.length === baseline.logical.initial.length && baseline.logical.hidden.every(x => x.visible === false) &&
      records.every(x => JSON.stringify({initial: x.logical?.initial, hidden: x.logical?.hidden}) === JSON.stringify({initial: baseline.logical.initial, hidden: baseline.logical.hidden})),
    // GH-51 AC-6 AC-9: non-drawn wrappers are compared by ID lookup between pass-off and pass-on. The manual group has no
    // UIL lookup; it records that as a feature difference and is compared by its drawn nodes, events and frame only.
    wrappers: checkedOrUnverified(records, 'non-drawn-wrapper-identity', x => x.logical && Object.hasOwn(x.logical, 'wrappers'), () => {
      const [off, on] = morph.map(x => x.logical.wrappers);
      return Array.isArray(off?.initial) && off.initial.length > 0 && Array.isArray(off.hidden) && off.hidden.length === off.initial.length &&
        off.initial.some(x => x.visible === true) && off.hidden.every(x => x.visible === false) && JSON.stringify(on) === JSON.stringify(off) &&
        manual.logical.wrappers === null && (manual.featureDifferences ?? []).includes('non-drawn-wrapper-lookup') &&
        morph.every(x => !(x.featureDifferences ?? []).includes('non-drawn-wrapper-lookup'));
    }),
    // Host focus: from the control before the canvas, Tab reaches the control after it, and Shift+Tab comes back.
    focus: checkedOrUnverified(records, 'focus', x => x.focus !== undefined, () =>
      records.every(x => x.focus?.canvasAttached === true && x.focus.forward === 'gh51-after' && x.focus.backward === 'gh51-before')),
    // Asset and fallback comparison does not apply when the document references no image; that is checked, not assumed.
    assets: checkedOrUnverified(records, 'asset-fallback', x => x.assets !== undefined || typeof x.notApplicable?.['asset-fallback'] === 'string', () =>
      records.every(x => Array.isArray(x.assets?.references) && x.assets.references.length === 0 && typeof x.notApplicable?.['asset-fallback'] === 'string')),
  };
  const {unverified, status} = verdict(checks, records);
  return {checks, inputCosts: inputCostSummary(records), unverified, status};
}

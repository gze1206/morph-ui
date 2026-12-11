import {requireThreeGroups, provenanceCheck, inputCostCheck, inputCostSummary, verdict} from './gh51-group-checks.js';
import {gh51CrossGroupWrapperItems} from './gh51-wrapper-logical.js';

// An item is checked from what every group recorded (true or false). When no group recorded it, every group must list
// `items` as unverified and the check is null: not checked, and the comparison defers. A record from only some groups fails.
function checkedOrUnverified(records, items, recorded, check) {
  const present = records.filter(recorded);
  if (present.length === records.length) return check() === true;
  return present.length === 0 && records.every(x => items.every(item => (x.unverified ?? []).includes(item))) ? null : false;
}
// Recorded by every group, or by none (null). The host focus probe is the runner's; without it nothing is listed.
function checkedOrAbsent(records, recorded, check) {
  const present = records.filter(recorded);
  if (present.length === records.length) return check() === true;
  return present.length === 0 ? null : false;
}
const lookupDifference = x => (x.featureDifferences ?? []).some(item => item?.feature === 'non-drawn-wrapper-lookup' || item === 'non-drawn-wrapper-lookup');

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
    // GH-51 AC-6 AC-9: non-drawn wrappers are compared by ID lookup between pass-off and pass-on. Only this comparison
    // confirms the wrapper identity, sibling order, geometry and clip, so a passing check clears those items from the
    // collectors' unverified lists. The manual group has no UIL lookup: it records that as an unsupported feature and is
    // compared by its drawn nodes, events and frame only.
    wrappers: checkedOrUnverified(records, gh51CrossGroupWrapperItems, x => x.logical && Object.hasOwn(x.logical, 'wrappers'), () => {
      const [off, on] = morph.map(x => x.logical.wrappers);
      return Array.isArray(off?.initial) && off.initial.length > 0 && Array.isArray(off.hidden) && off.hidden.length === off.initial.length &&
        off.initial.some(x => x.visible === true) && off.hidden.every(x => x.visible === false) && JSON.stringify(on) === JSON.stringify(off) &&
        manual.logical.wrappers === null && JSON.stringify(manual.featureDifferences) === JSON.stringify([{feature: 'non-drawn-wrapper-lookup', status: 'unsupported'}]) &&
        morph.every(x => Array.isArray(x.featureDifferences) && !lookupDifference(x));
    }),
    // Focus is not on the measured path (direct scene install, no mountUil focus wiring): every group says so.
    focus: checkedOrUnverified(records, ['focus'], x => typeof x.notApplicable?.focus === 'string', () => true),
    // Host focus pass-through (the runner's probe): from the control before the canvas, Tab reaches the control after it,
    // and Shift+Tab comes back. It shows the canvas takes no focus stop in the host page, not MorphUI focus semantics.
    hostFocus: checkedOrAbsent(records, x => x.hostFocus !== undefined, () =>
      records.every(x => x.hostFocus?.canvasAttached === true && x.hostFocus.forward === 'gh51-after' && x.hostFocus.backward === 'gh51-before')),
    // Asset and fallback comparison does not apply when the document references no image; that is checked, not assumed.
    assets: checkedOrUnverified(records, ['asset-fallback'], x => x.assets !== undefined || typeof x.notApplicable?.['asset-fallback'] === 'string', () =>
      records.every(x => Array.isArray(x.assets?.references) && x.assets.references.length === 0 && typeof x.notApplicable?.['asset-fallback'] === 'string')),
  };
  const {unverified, status} = verdict(checks, records, checks.wrappers === true ? gh51CrossGroupWrapperItems : []);
  return {checks, inputCosts: inputCostSummary(records), unverified, status};
}

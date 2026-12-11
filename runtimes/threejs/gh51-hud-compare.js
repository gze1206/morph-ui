import {requireThreeGroups, provenanceCheck, inputCostCheck, inputCostSummary, verdict} from './gh51-group-checks.js';

// HUD and inventory groups must draw the same pixels at first display and after every state step of the common replay.
function compareStateGroups(records, {workload = false} = {}) {
  const baseline = requireThreeGroups(records);
  const frames = Array.isArray(baseline.frames) && baseline.frames.length > 0 &&
    baseline.frames.every(x => /^[a-f0-9]{64}$/.test(x.sha256)) &&
    records.every(x => Array.isArray(x.frames) && x.frames.length === baseline.frames.length &&
      x.frames.every((frame, index) => frame.hasPixels === true && frame.step === baseline.frames[index].step && frame.sha256 === baseline.frames[index].sha256));
  const checks = {
    provenance: provenanceCheck(records, baseline),
    ...(workload ? {workload: typeof baseline.workload === 'string' && records.every(x => x.workload === baseline.workload)} : {}),
    frames,
    events: Array.isArray(baseline.events) && baseline.events.length > 0 && records.every(x => JSON.stringify(x.events) === JSON.stringify(baseline.events)),
    replay: records.every(x => x.replayPass === true),
    // Every group waits for the same images; only the failures the replay expects (a missing image) are allowed.
    assets: Number.isInteger(baseline.assets?.expected) && baseline.assets.expected > 0 &&
      records.every(x => x.assets?.expected === baseline.assets.expected && x.assets.loaded + x.assets.failed === x.assets.expected &&
        x.assets.failed === (baseline.assets.expectedFailed ?? 0) && (x.assets.expectedFailed ?? 0) === (baseline.assets.expectedFailed ?? 0)),
    intervals: typeof baseline.prepareStart === 'string' && records.every(x => x.prepareStart === baseline.prepareStart),
    inputCost: inputCostCheck(records),
  };
  const {unverified, status} = verdict(checks, records);
  return {checks, inputCosts: inputCostSummary(records), unverified, status};
}

export function compareHudGroups(records) {
  return compareStateGroups(records);
}

// Inventory 24 and 100 share the collector, so the records must also name the same workload.
export function compareInventoryGroups(records) {
  return compareStateGroups(records, {workload: true});
}

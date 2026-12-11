import {requireThreeGroups, provenanceCheck, inputCostCheck, inputCostSummary, verdict} from './gh51-group-checks.js';

// HUD groups must draw the same pixels at first display and after every state step of the common replay.
export function compareHudGroups(records) {
  const baseline = requireThreeGroups(records);
  const frames = Array.isArray(baseline.frames) && baseline.frames.length > 0 &&
    baseline.frames.every(x => /^[a-f0-9]{64}$/.test(x.sha256)) &&
    records.every(x => Array.isArray(x.frames) && x.frames.length === baseline.frames.length &&
      x.frames.every((frame, index) => frame.hasPixels === true && frame.step === baseline.frames[index].step && frame.sha256 === baseline.frames[index].sha256));
  const checks = {
    provenance: provenanceCheck(records, baseline),
    frames,
    events: Array.isArray(baseline.events) && baseline.events.length > 0 && records.every(x => JSON.stringify(x.events) === JSON.stringify(baseline.events)),
    replay: records.every(x => x.replayPass === true),
    // Every group waits for the same images and none may fail.
    assets: Number.isInteger(baseline.assets?.expected) && baseline.assets.expected > 0 &&
      records.every(x => x.assets?.expected === baseline.assets.expected && x.assets.loaded === x.assets.expected && x.assets.failed === 0),
    intervals: typeof baseline.prepareStart === 'string' && records.every(x => x.prepareStart === baseline.prepareStart),
    inputCost: inputCostCheck(records),
  };
  const {unverified, status} = verdict(checks, records);
  return {checks, inputCosts: inputCostSummary(records), unverified, status};
}

import {requireThreeGroups, provenanceCheck, inputCostCheck, inputCostSummary, verdict} from './gh51-group-checks.js';

export function compareWrapperGroups(records) {
  const baseline = requireThreeGroups(records);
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
      records.every(x => JSON.stringify(x.logical) === JSON.stringify(baseline.logical)),
  };
  const {unverified, status} = verdict(checks, records);
  return {checks, inputCosts: inputCostSummary(records), unverified, status};
}

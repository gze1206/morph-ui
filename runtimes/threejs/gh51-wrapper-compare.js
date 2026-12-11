export function compareWrapperGroups(records) {
  const expected = ['pass-off', 'pass-on', 'manual-optimized'];
  if (!Array.isArray(records) || records.length !== 3 || expected.some(group => records.filter(x => x.group === group).length !== 1)) {
    throw new Error('Expected three groups exactly once.');
  }
  const baseline = records.find(x => x.group === 'pass-off');
  const checks = {
    frame: /^[a-f0-9]{64}$/.test(baseline.frameSha256) && records.every(x => x.hasPixels === true && x.frameSha256 === baseline.frameSha256),
    events: Array.isArray(baseline.events) && baseline.events.length > 0 && records.every(x => JSON.stringify(x.events) === JSON.stringify(baseline.events)),
    hidden: records.every(x => x.visibleAfterHide === false),
    replay: records.every(x => x.replayPass === true),
  };
  const unverified = [...new Set(records.flatMap(x => x.unverified ?? ['unspecified']))].sort();
  return {checks, unverified, status: Object.values(checks).every(Boolean) ? (unverified.length ? 'defer' : 'pass') : 'fail'};
}

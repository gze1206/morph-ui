// One wrapper collector output that compareWrapperGroups passes with the other two groups' outputs: same provenance,
// frame, events, drawn and wrapper snapshots, host focus pass-through, no image references. Tests change it to fail.
export const gh51CrossGroupWrapperItems = ['non-drawn-wrapper-identity', 'non-drawn-wrapper-sibling-order', 'non-drawn-wrapper-geometry-and-clip'];

export function passingWrapperRecord(group) {
  const manual = group === 'manual-optimized';
  const drawn = visible => [{id: 'lower', order: 0, rect: [0, 0, 1, 1], visible, color: 'ff0000', opacity: 1}];
  const wrapper = visible => [{id: 'example', parent: null, order: 0, rect: [3, 4, 33, 34], clip: null, visible, opacity: 0}];
  return {group, engine: 'threejs', workload: 'wrappers', stage: 'display', browser: 'fake',
    sourceCommit: 'c'.repeat(40), sourceClean: true, artifactSha256: 'd'.repeat(64), fixtureSha256: 'e'.repeat(64), replaySha256: 'f'.repeat(64),
    flattenStaticWrappers: manual ? null : group === 'pass-on',
    frameSha256: 'a'.repeat(64), hasPixels: true, replayPass: true, events: [{id: 'lower', event: 'click'}], visibleAfterHide: false, prepareStart: 'object-build',
    metrics: manual ? {'frame-ms': 1, 'prepare-ms': 1} : {'frame-ms': 1, 'prepare-ms': 1, 'read-ms': 1, 'parse-ms': 1},
    notApplicable: {...(manual ? {'read-ms': 'no input', 'parse-ms': 'no input'} : {}), 'asset-fallback': 'no image', focus: 'direct scene install'},
    assets: {references: []},
    logical: {initial: drawn(true), hidden: drawn(false), wrappers: manual ? null : {initial: wrapper(true), hidden: wrapper(false)}},
    featureDifferences: manual ? [{feature: 'non-drawn-wrapper-lookup', status: 'unsupported'}] : [],
    hostFocus: {forward: 'gh51-after', backward: 'gh51-before', canvasAttached: true},
    unverified: [...gh51CrossGroupWrapperItems], measurementReady: false};
}

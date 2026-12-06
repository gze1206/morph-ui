import assert from 'node:assert/strict';
import { copyFileSync, lstatSync, mkdirSync, mkdtempSync, readFileSync, realpathSync, rmSync, statSync, symlinkSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { isAbsolute, join, relative, sep } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { resolveBinding } from '../runtimes/threejs/bindings.js';
import { buildUil } from '../runtimes/threejs/builder.js';
import { validateUil } from '../runtimes/threejs/uil-loader.js';
import { Raycaster, Vector3 } from '../runtimes/threejs/vendor/three.module.min.js';

const fixtureRoot = new URL('./fixtures/', import.meta.url);
const readFixture = (path) => JSON.parse(readFileSync(new URL(path, fixtureRoot), 'utf8'));
const repositoryRoot = fileURLToPath(new URL('../', import.meta.url));
const missingImage = 'uil-fixture-missing.png';

function loadCaseDocuments(cases) {
  const documents = new Map();
  for (const entry of cases) {
    assert.match(entry.source, /^(?:inventory|uil-v1|phase2)\/[a-z0-9-]+\.json$/);
    const source = readFixture(entry.source);
    const document = entry.variant ? source[entry.variant] : source;
    assert.ok(!documents.has(entry.id), `Duplicate case ${entry.id}`);
    documents.set(entry.id, document);
  }
  return documents;
}

function indexNodes(root) {
  const nodes = new Map();
  function walk(node, parentX, parentY) {
    const { x, y, width, height } = node.layout;
    assert.ok(!nodes.has(node.id), `Duplicate node ${node.id}`);
    assert.ok([x, y, width, height].every(Number.isFinite), `Invalid layout for ${node.id}`);
    assert.ok(width >= 0 && height >= 0, `Negative size for ${node.id}`);
    const absolute = [parentX + x, parentY + y, width, height];
    nodes.set(node.id, { node, absolute });
    for (const child of node.children) walk(child, absolute[0], absolute[1]);
  }
  walk(root, 0, 0);
  return nodes;
}

function assertCaseObservations(cases) {
  const documents = loadCaseDocuments(cases);
  const scenarios = ['inventory-24', 'inventory-100', 'hud', 'wrappers'];
  for (const id of scenarios) {
    const entry = cases.find((candidate) => candidate.id === id);
    assert.ok(entry, `Missing common case ${id}`);
    const document = validateUil(documents.get(id));
    assert.equal(document.version, 1, id);
    assert.equal(document.root.id, entry.root, id);
    assert.deepEqual([document.viewport.width, document.viewport.height], entry.viewport, id);
    const nodes = indexNodes(document.root);
    assert.ok(entry.nodes.length >= 3, `Missing representative observations for ${id}`);
    const ids = new Set(entry.nodes.map((node) => node.id));
    assert.equal(ids.size, entry.nodes.length, `Duplicate observation in ${id}`);
    assert.ok(entry.nodes.some(({ children }) => children?.length > 0), `Missing child order for ${id}`);
    assert.ok(entry.nodes.some(({ style }) => Object.keys(style ?? {}).length > 0), `Missing visual style for ${id}`);
    for (const expected of entry.nodes) {
      const actual = nodes.get(expected.id);
      assert.ok(actual, `Missing node ${expected.id}`);
      assert.deepEqual(actual.absolute, expected.absolute, expected.id);
      if (expected.children) {
        assert.deepEqual(actual.node.children.map((child) => child.id), expected.children, expected.id);
      }
      for (const [field, value] of Object.entries(expected.style ?? {})) {
        assert.deepEqual(actual.node.style[field], value, `${expected.id}.${field}`);
      }
    }
    if (id.startsWith('inventory-')) {
      const { node: grid } = nodes.get(entry.slots);
      assert.equal(grid.kind, 'grid');
      assert.deepEqual(grid.children.map((node) => node.id),
        Array.from({ length: Number(id.split('-')[1]) }, (_, index) => `${entry.slots}/nslot-${index}`));
    }
  }
}

test('GH-25 AC-1: common UIL cases preserve layout, hierarchy and visual declarations', () => {
  assertCaseObservations(readFixture('phase2/cases.json').cases);
});

test('GH-25 AC-1: rejects duplicate observations and missing hierarchy or style coverage', () => {
  const { cases } = readFixture('phase2/cases.json');
  const mutations = [
    [(nodes) => [nodes[0], nodes[0], nodes[0]], /Duplicate observation/],
    [(nodes) => nodes.map(({ id, absolute, style }) => ({ id, absolute, style })), /Missing child order/],
    [(nodes) => nodes.map(({ id, absolute, children }) => ({ id, absolute, children })), /Missing visual style/],
  ];
  for (const [mutate, expectedError] of mutations) {
    const invalid = cases.map((entry) => entry.id === 'inventory-24'
      ? { ...entry, nodes: mutate(entry.nodes) }
      : entry);
    assert.throws(() => assertCaseObservations(invalid), expectedError);
  }
});

function replayHit(document, state, [x, y]) {
  // The builder needs canvas text surfaces even when only geometry is queried.
  const noop = () => {};
  const ctx = {
    clearRect: noop, save: noop, beginPath: noop, rect: noop, clip: noop,
    measureText: () => ({ width: 0 }), fillText: noop, restore: noop,
  };
  globalThis.document = { createElement: () => ({ getContext: () => ctx }) };
  let ui;
  try {
    ui = buildUil(document, { state, resolveAsset: () => null, onDiagnostic: noop });
    const from = ui.root.localToWorld(new Vector3(x, y, 5));
    const hit = ui.pick(new Raycaster(from, new Vector3(0, 0, -1)));
    return hit ? [hit] : [];
  } finally {
    ui?.dispose();
    delete globalThis.document;
  }
}

function assertInside(root, target, message) {
  const fromRoot = relative(root, target);
  assert.ok(fromRoot && !isAbsolute(fromRoot) && fromRoot !== '..' && !fromRoot.startsWith(`..${sep}`), message);
}

function expectedImage(node, reference, assetRoot) {
  const path = reference === missingImage ? node.style?.image ?? null : reference;
  if (path === null) return null;
  const relativePath = path.replace(/^\.\.\/games\/assets\//, '');
  assert.match(relativePath, /^(?:[a-z0-9_-]+\/)+[a-z0-9_-]+\.png$/i, `Invalid replay asset ${path}`);
  const file = join(assetRoot, relativePath);
  assert.ok(lstatSync(file, { throwIfNoEntry: false }), `Missing replay asset ${path}`);
  const resolved = realpathSync.native(file);
  assertInside(assetRoot, resolved, `Replay asset escapes asset root: ${path}`);
  assert.ok(statSync(resolved).isFile(), `Replay asset is not a file: ${path}`);
  return path;
}

function assertReplay({ sequences, targets }, documents, repository = repositoryRoot) {
  const root = realpathSync.native(repository);
  const assetRoot = realpathSync.native(join(root, 'games', 'assets'));
  assertInside(root, assetRoot, 'Asset root escapes repository');
  assert.equal(lstatSync(join(assetRoot, missingImage), { throwIfNoEntry: false }), undefined,
    'Missing-image sentinel must stay absent');
  assert.deepEqual(Object.keys(targets).sort(), ['godot', 'threejs', 'unity']);
  assert.deepEqual(targets.godot, {
    replay: 'runtime', focus: 'clicked-control', eventChannel: 'uil_event',
  }, 'Godot target metadata');
  assert.deepEqual(targets.threejs, {
    replay: 'runtime', focus: 'host-tab-order', eventChannel: 'uil-event',
  }, 'Three.js target metadata');
  assert.equal(targets.unity.replay, 'editor-import');
  const methods = new Set();
  const startCases = new Set();
  const sequenceIds = new Set();
  const nodesByCase = new Map();

  for (const { id, initial, steps } of sequences) {
    assert.ok(!sequenceIds.has(id), `Duplicate replay sequence ${id}`);
    sequenceIds.add(id);
    let active = initial;
    let state = {};
    let precedingHit;
    startCases.add(initial);
    for (const { action, case: candidate, patch, point, expect } of steps) {
      methods.add(action);
      if (action === 'state') {
        assert.ok(patch && typeof patch === 'object' && !Array.isArray(patch), `Invalid state patch in ${id}`);
        state = { ...state, ...patch };
      }
      if (action === 'replace') {
        assert.ok(documents.has(candidate), `Unknown replacement ${candidate}`);
        assert.equal(typeof expect.accepted, 'boolean');
        if (expect.accepted) {
          validateUil(documents.get(candidate));
          active = candidate;
        } else {
          assert.throws(() => validateUil(documents.get(candidate)), /Invalid UIL:/);
        }
        assert.equal(expect.active, active, 'Unexpected active case after replacement');
      }
      const doc = documents.get(active);
      assert.ok(doc, `Unknown active case ${active}`);
      if (!nodesByCase.has(active)) nodesByCase.set(active, indexNodes(doc.root));
      const nodes = nodesByCase.get(active);
      const bindings = expect.bindings ?? [];
      if (action === 'state') {
        for (const { node } of nodes.values()) {
          const key = node.bind?.image;
          if (key != null && Object.hasOwn(patch, key)) {
            assert.ok(bindings.some(({ id, field }) => id === node.id && field === 'image'),
              `Missing image observation for ${node.id} after patching ${key}`);
          }
        }
      }
      let hit = [];
      if (action === 'click') {
        assert.equal(point.length, 2);
        assert.ok(point.every(Number.isFinite));
        assert.ok(point[0] >= 0 && point[0] < doc.viewport.width);
        assert.ok(point[1] >= 0 && point[1] < doc.viewport.height);
        hit = replayHit(doc, state, point);
        assert.deepEqual(hit, expect.events, `${id} click hit at ${point}`);
      }
      for (const observation of bindings) {
        const node = nodes.get(observation.id)?.node;
        assert.equal(typeof node?.bind?.[observation.field], 'string', observation.id);
        assert.ok(Object.hasOwn(observation, 'value'));
        const bound = resolveBinding(node, state)[observation.field];
        const isImage = observation.field === 'image';
        const value = isImage ? expectedImage(node, bound, assetRoot) : bound;
        assert.deepEqual(value, observation.value, `${observation.id} ${observation.field} binding`);
      }
      if (action === 'focus') {
        assert.equal(expect.godot, precedingHit, 'Godot focus must match preceding click');
        assert.equal(nodes.get(expect.godot)?.node.kind, 'button');
        assert.equal(expect.threejs, 'host-after');
      }
      precedingHit = hit[0]?.id;
    }
  }
  assert.deepEqual([...startCases].sort(), ['hud', 'inventory-100', 'inventory-24', 'replacement-before', 'wrappers']);
  assert.deepEqual([...methods].sort(), ['click', 'focus', 'replace', 'state']);

  for (const field of ['declarations', 'diagnostics']) {
    assert.ok(targets.unity[field].length > 0, `Unity must name ${field}`);
    for (const expected of targets.unity[field]) {
      const node = indexNodes(documents.get(expected.case).root).get(expected.id)?.node;
      const [group, key] = expected.field.split('.');
      assert.deepEqual(node?.[group]?.[key], expected.value, expected.id);
    }
  }
}

test('GH-25 AC-2: replay inputs and target observations resolve against common UIL', () => {
  const { cases } = readFixture('phase2/cases.json');
  assertReplay(readFixture('phase2/replay.json'), loadCaseDocuments(cases));
});

test('GH-25 AC-2: rejects wrong hits, image values and incomplete target metadata', async (t) => {
  const { cases } = readFixture('phase2/cases.json');
  const documents = loadCaseDocuments(cases);
  const mutations = [
    ['click position', (replay) => { replay.sequences[0].steps[1].point = [0, 0]; }, /click hit/],
    ['image value', (replay) => { replay.sequences[0].steps[0].expect.bindings[1].value = 123; }, /image binding/],
    ['image path', (replay) => { replay.sequences[0].steps[0].patch.slotIcon0 = '../games/assets/items/absent.png'; }, /Missing replay asset/],
    ['Godot event channel', (replay) => { delete replay.targets.godot.eventChannel; }, /Godot target metadata/],
    ['Three.js focus', (replay) => { delete replay.targets.threejs.focus; }, /Three.js target metadata/],
    ['Godot focus target', (replay) => {
      const wrappers = replay.sequences.find(({ id }) => id === 'nested-wrappers');
      wrappers.steps.find(({ action }) => action === 'focus').expect.godot = 'example/outer/inner/lower';
    }, /Godot focus must match preceding click/],
  ];
  for (const [name, mutate, expectedError] of mutations) {
    await t.test(name, () => {
      const replay = readFixture('phase2/replay.json');
      mutate(replay);
      assert.throws(() => assertReplay(replay, documents), expectedError);
    });
  }
});

test('GH-25 AC-2: requires an observation for an image patched by state', () => {
  const { cases } = readFixture('phase2/cases.json');
  const documents = loadCaseDocuments(cases);
  const invalidImage = readFixture('phase2/replay.json');
  const replace = invalidImage.sequences.find(({ id }) => id === 'document-replacement');
  const imageStep = replace.steps.at(-1);
  delete imageStep.expect.bindings;
  imageStep.patch.art = 'ui/absent.png';
  assert.throws(() => assertReplay(invalidImage, documents), /Missing image observation/);
});

test('GH-25 AC-2: rejects a present fallback sentinel and assets outside the asset root', async (t) => {
  const sandbox = mkdtempSync(join(tmpdir(), 'morph-phase2-assets-'));
  t.after(() => rmSync(sandbox, { recursive: true, force: true }));
  const repository = join(sandbox, 'repo');
  const assetRoot = join(repository, 'games', 'assets');
  const { cases } = readFixture('phase2/cases.json');
  const documents = loadCaseDocuments(cases);
  const replay = readFixture('phase2/replay.json');
  const sword = fileURLToPath(new URL('../games/assets/items/sword.png', import.meta.url));
  mkdirSync(assetRoot, { recursive: true });

  await t.test('present missing-image sentinel', () => {
    const sentinel = join(assetRoot, 'uil-fixture-missing.png');
    copyFileSync(sword, sentinel);
    try {
      assert.throws(() => assertReplay(replay, documents, repository), /Missing-image sentinel must stay absent/);
    } finally {
      rmSync(sentinel);
    }
  });

  await t.test('junction or symlink escaping the asset root', () => {
    const external = join(sandbox, 'external');
    mkdirSync(external);
    copyFileSync(sword, join(external, 'sword.png'));
    symlinkSync(external, join(assetRoot, 'items'), process.platform === 'win32' ? 'junction' : 'dir');
    assert.throws(() => assertReplay(replay, documents, repository), /Replay asset escapes asset root/);
  });
});

function assertBenchmark(contract, sequences) {
  assert.deepEqual(contract.planEvidence, {
    planId: 'sha256-of-frozen-plan-bytes',
    freeze: ['plan-id', 'frozen-plan', 'timestamped-freeze-record'],
    run: ['plan-id', 'timestamped-run-start-record'],
    order: 'freeze-before-run-start',
    change: 'freeze-new-plan-id-and-rerun',
  });
  const startsBySequence = new Map(sequences.map(({ id, initial }) => [id, initial]));
  assert.deepEqual(contract.workloads.map(({ id, sequence }) => [id, sequence, startsBySequence.get(sequence)]), [
    ['inventory-24', 'inventory-24-first-display', 'inventory-24'],
    ['inventory-100', 'inventory-100-first-display', 'inventory-100'],
    ['hud', 'hud-updates', 'hud'],
    ['wrappers', 'nested-wrappers', 'wrappers'],
    ['replacement', 'document-replacement', 'replacement-before'],
  ], 'Workload replay and initial case');
  const firstDraw = ['prepare-ms', 'first-draw-ms', 'frame-ms'];
  const update = ['update-cpu-ms', 'frame-ms'];
  assert.deepEqual(contract.workloads.map(({ id, stage, metrics }) => [id, stage, metrics]), [
    ['inventory-24', 'first-draw', firstDraw],
    ['inventory-100', 'first-draw', firstDraw],
    ['hud', 'update-and-frame', update],
    ['wrappers', 'first-draw', firstDraw],
    ['replacement', 'update-and-frame', update],
  ]);
  assert.deepEqual(contract.rejectedReplacement, {
    metrics: ['update-cpu-ms'],
    'frame-ms': 'not-applicable',
  });
  assert.deepEqual(contract.runtimeGroups, ['pass-off', 'pass-on', 'manual-optimized']);
  assert.deepEqual(contract.editorScope, { target: 'unity', stage: 'editor-import-and-clone' });
  assert.deepEqual(contract.predeclare, [
    'groups', 'environment', 'workload-and-readiness', 'cache-policy', 'timed-intervals',
    'warmups', 'sample-count', 'group-order', 'primary-metric', 'noise-and-adoption-thresholds',
  ]);
  assert.deepEqual(contract.environment, [
    'commit', 'command', 'fixture-sha256', 'asset-sha256', 'os', 'cpu', 'gpu', 'driver',
    'engine-and-browser', 'renderer', 'build-mode', 'resolution-and-dpr', 'font',
    'vsync-and-frame-limit', 'background-load', 'process-engine-file-cache',
  ]);
  assert.deepEqual(contract.report, ['unit', 'interval', 'n', 'p50', 'p95', 'raw-samples', 'missing-and-excluded', 'reproduction']);
  assert.deepEqual(contract.decisions, ['adopt', 'defer', 'reject']);
}

test('GH-25 AC-3: measurement contract fixes workloads and requires a predeclared plan', () => {
  const { sequences } = readFixture('phase2/replay.json');
  assertBenchmark(readFixture('phase2/benchmark.json'), sequences);
});

test('GH-25 AC-3: rejects a swapped replay or a mismatched initial case', () => {
  const { sequences } = readFixture('phase2/replay.json');
  const contract = readFixture('phase2/benchmark.json');
  const reordered = [...sequences];
  [reordered[1], reordered[2]] = [reordered[2], reordered[1]];
  const swapped = structuredClone(contract);
  [swapped.workloads[1].sequence, swapped.workloads[2].sequence] = [swapped.workloads[2].sequence, swapped.workloads[1].sequence];
  assert.throws(() => assertBenchmark(swapped, reordered), /Workload replay and initial case/);

  const wrongInitial = sequences.map((entry) => entry.id === 'hud-updates' ? { ...entry, initial: 'inventory-100' } : entry);
  assert.throws(() => assertBenchmark(contract, wrongInitial), /Workload replay and initial case/);
});

import * as THREE from './vendor/three.module.min.js';
import {buildUil} from './builder.js';
import {validateUil} from './uil-loader.js';
import {collectThreeWorkloads} from './gh51-collector.js';
import {trackAssetLoads} from './gh51-asset-tracker.js';
import {assetBaseForWorkload, createAssetScope} from './gh51-asset-scope.js';

function makeHost(initial = {}, tracker, workload, expectedMissing) {
  const renderer = new THREE.WebGLRenderer({antialias: true, alpha: true});
  renderer.localClippingEnabled = true;
  renderer.setPixelRatio(1);
  document.body.appendChild(renderer.domElement);
  const scene = new THREE.Scene();
  const state = {...initial};
  const diagnostics = [];
  const assetBase = assetBaseForWorkload(workload);
  const expected = expectedMissing.map(item => ({id: item.id, url: new URL(item.path, new URL(assetBase, document.baseURI)).href}));
  const waitForAssets = createAssetScope(tracker, diagnostics, expected);
  let ui, camera;
  function install(doc) {
    const next = buildUil(doc, {state, assetBase, onDiagnostic: diagnostic => {
      if (diagnostic.kind === 'image') diagnostics.push({id: diagnostic.id, url: String(diagnostic.url)});
    }});
    const nextCamera = new THREE.OrthographicCamera(0, doc.viewport.width, 0, doc.viewport.height, -100, 100);
    nextCamera.position.z = 10;
    renderer.setSize(doc.viewport.width, doc.viewport.height);
    scene.add(next.root);
    ui?.dispose();
    ui = next;
    camera = nextCamera;
  }
  return {
    prepare(doc) { install(doc); },
    waitForAssets,
    update(patch) { Object.assign(state, patch); ui.updateState(state, Object.keys(patch)); },
    replace(doc) {
      try { validateUil(doc); } catch (error) { return {accepted: false, reason: String(error.message)}; }
      install(doc);
      return {accepted: true};
    },
    draw() {
      renderer.render(scene, camera);
      renderer.getContext().finish();
    },
    counts() {
      let nodes = 0;
      ui.root.traverse(() => nodes++);
      return {nodes, draws: renderer.info.render.calls};
    },
    dispose() { ui?.dispose(); renderer.dispose(); renderer.domElement.remove(); },
  };
}

export async function measureThreeWorkloads() {
  async function read(path) {
    const response = await fetch(path);
    if (!response.ok) throw new Error(`Fixture ${path}: HTTP ${response.status}`);
    return response.json();
  }
  // Recorded first displays read their fixture inside prepare-ms; no-store keeps every read on the local server.
  const firstDisplayPaths = {'inventory-24': '/tests/fixtures/inventory/24-6.json', 'inventory-100': '/tests/fixtures/inventory/100-10.json'};
  async function readFirstDisplay(workload) {
    const response = await fetch(firstDisplayPaths[workload], {cache: 'no-store'});
    if (!response.ok) throw new Error(`Fixture ${workload}: HTTP ${response.status}`);
    return response.text();
  }
  const [hud, replacement, replay] = await Promise.all([
    read('/tests/fixtures/uil-v1/hud.json'), read('/tests/fixtures/uil-v1/replacement.json'),
    read('/tests/fixtures/phase2/replay.json'),
  ]);
  const sequence = id => replay.sequences.find(x => x.id === id).steps;
  const initialState = id => sequence(id).find(x => x.action === 'state').patch;
  const inventory100Step = sequence('inventory-100-first-display').find(x => x.action === 'state');
  const inventory100Missing = inventory100Step.expect.bindings.filter(x => x.field === 'image' && x.value === null)
    .map(x => ({id: x.id, path: inventory100Step.patch.slotIcon0}));
  const hudPatches = sequence('hud-updates').filter(x => x.action === 'state').map(x => x.patch);
  const beforeReplace = sequence('document-replacement');
  const replacementState = Object.assign({}, ...beforeReplace.slice(0, beforeReplace.findIndex(x => x.action === 'replace'))
    .filter(x => x.action === 'state').map(x => x.patch));
  let previous = performance.now(), timerResolutionMs = Infinity;
  for (let i = 0; i < 10000; i++) {
    const current = performance.now();
    if (current > previous) timerResolutionMs = Math.min(timerResolutionMs, current - previous);
    previous = current;
  }
  if (!Number.isFinite(timerResolutionMs)) timerResolutionMs = null;
  const tracker = trackAssetLoads(THREE.TextureLoader.prototype, 10000);
  try {
    const records = await collectThreeWorkloads({docs: {hud, ...replacement}, readFirstDisplay, hudPatches,
      initialStates: {inventory24: initialState('inventory-24-first-display'), inventory100: initialState('inventory-100-first-display')},
      replacementState, timerResolutionMs, makeHost: (initial, workload) => makeHost(initial, tracker, workload,
        workload === 'inventory-100' ? inventory100Missing : workload === 'replacement' ? [{id: 'missing', path: replacement.expected.missingArt}] : [])});
    return {measurementReady: false, crossOriginIsolated: globalThis.crossOriginIsolated, timerResolutionMs, records,
      rendererOptions: {antialias: true, alpha: true, preserveDrawingBuffer: false}, execution: 'same page, sequential',
      assetReadiness: 'loads settled; required asset and fallback correctness remain unverified',
      notes: 'frame-ms includes WebGL finish, not compositing or presentation; host setup and input wiring are excluded; inventory prepare-ms includes a no-store fixture read and JSON parse, HUD and replacement fixtures are read beforehand.'};
  } finally { tracker.restore(); }
}

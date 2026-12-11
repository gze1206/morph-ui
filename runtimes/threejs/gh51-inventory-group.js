import * as THREE from './vendor/three.module.min.js';
import {buildUil} from './builder.js';
import {buildManualInventory} from './benchmark-manual-inventory.js';

const fixtures = {'inventory-24': '/tests/fixtures/inventory/24-6.json', 'inventory-100': '/tests/fixtures/inventory/100-10.json'};
const assetBase = '/runtimes/';
const assetTimeoutMs = 10000;

// Image loads the builder starts for a document and state: static images and bound images with a non-empty path.
function countLoads(node, state) {
  const bound = node.bind?.image != null && typeof state[node.bind.image] === 'string' && state[node.bind.image] ? 1 : 0;
  return (bound || node.style?.image ? 1 : 0) + (node.children ?? []).reduce((sum, child) => sum + countLoads(child, state), 0);
}

// One inventory group per call (GH-51 AC-3). The replay's first state is the initial state of the first display;
// later state steps are timed updates and clicks are checked outside timings.
export async function measureInventoryGroup(group, workload) {
  if (!['pass-off', 'pass-on', 'manual-optimized'].includes(group)) throw new Error('Unknown inventory group');
  if (!fixtures[workload]) throw new Error('Unknown inventory workload');
  const manual = group === 'manual-optimized';
  const count = workload === 'inventory-24' ? 24 : 100;
  // The UIL fixture is the MorphUI groups' input; its no-store read and parse are timed apart from prepare-ms.
  const readStart = performance.now();
  const response = await fetch(fixtures[workload], {cache: 'no-store'});
  if (!response.ok) throw new Error(`Fixture ${workload}: HTTP ${response.status}`);
  const text = await response.text();
  const received = performance.now();
  const doc = JSON.parse(text);
  const parsed = performance.now();
  const replayResponse = await fetch('/tests/fixtures/phase2/replay.json');
  if (!replayResponse.ok) throw new Error(`Fixture replay: HTTP ${replayResponse.status}`);
  const steps = (await replayResponse.json()).sequences.find(x => x.id === `${workload}-first-display`).steps;
  const first = steps.findIndex(x => x.action === 'state');
  const initial = steps[first].patch;
  // Bound images the replay expects to be absent although the state names a path are intended load failures.
  // Paths are compared as resolved URL paths, the form both the builder and the manual path report.
  const assetPath = path => new URL(path, new URL(assetBase, document.baseURI)).pathname;
  const expectedFailedPaths = steps[first].expect.bindings.flatMap(x => {
    const slot = /nslot-(\d+)\/nicon$/.exec(x.id);
    const path = slot ? initial[`slotIcon${slot[1]}`] : null;
    return x.field === 'image' && x.value === null && typeof path === 'string' && path.length > 0 ? [assetPath(path)] : [];
  }).sort();
  const expectedFailed = expectedFailedPaths.length;
  let previous = performance.now(), timerResolutionMs = Infinity;
  for (let i = 0; i < 10000; i++) {
    const current = performance.now();
    if (current > previous) timerResolutionMs = Math.min(timerResolutionMs, current - previous);
    previous = current;
  }
  if (!Number.isFinite(timerResolutionMs)) timerResolutionMs = null;

  const {width, height} = doc.viewport;
  const renderer = new THREE.WebGLRenderer({alpha: true, preserveDrawingBuffer: true});
  renderer.localClippingEnabled = true;
  renderer.setPixelRatio(1);
  renderer.setSize(width, height);
  const scene = new THREE.Scene();
  const camera = new THREE.OrthographicCamera(0, width, 0, height, -100, 100);
  camera.position.z = 10;
  camera.updateWorldMatrix(true, false);
  const gl = renderer.getContext();
  const pixels = new Uint8Array(width * height * 4);
  async function capture(step) {
    gl.readPixels(0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, pixels);
    const digest = await crypto.subtle.digest('SHA-256', pixels);
    return {step, sha256: Array.from(new Uint8Array(digest), n => n.toString(16).padStart(2, '0')).join(''),
      hasPixels: pixels.some((value, index) => index % 4 === 3 && value !== 0)};
  }
  function draw() {
    renderer.render(scene, camera);
    gl.finish();
  }

  const assets = {expected: 0, loaded: 0, failed: 0, expectedFailed, failedPaths: [], expectedFailedPaths};
  let settle = null;
  const progress = () => { if (settle && assets.loaded + assets.failed >= assets.expected) settle(); };
  const loaded = () => { assets.loaded++; progress(); };
  const failed = url => { assets.failed++; assets.failedPaths.push(assetPath(url)); assets.failedPaths.sort(); progress(); };

  const state = {...initial};
  let ui;
  try {
    const start = performance.now();
    ui = manual
      ? buildManualInventory(count, {state: {...state}, assetBase, onLoad: loaded, onError: failed})
      : buildUil(doc, {flattenStaticWrappers: group === 'pass-on', state: {...state}, assetBase, onChange: loaded,
        onDiagnostic: diagnostic => { if (diagnostic.kind === 'image') failed(diagnostic.url); }});
    scene.add(ui.root);
    const built = performance.now();
    assets.expected = manual ? ui.loads : countLoads(doc.root, state);
    let timer;
    const settled = new Promise(resolve => { settle = resolve; });
    progress();
    const timedOut = await Promise.race([settled.then(() => false),
      new Promise(resolve => { timer = setTimeout(() => resolve(true), assetTimeoutMs); })]);
    clearTimeout(timer);
    if (timedOut) throw new Error(`Inventory assets did not settle within ${assetTimeoutMs} ms`);
    const prepared = performance.now();
    draw();
    const firstDraw = performance.now();
    let nodes = 0;
    ui.root.traverse(() => nodes++);
    const draws = renderer.info.render.calls;
    const frames = [await capture('first-display')];

    const updates = [], events = [];
    let replayPass = true;
    for (const [index, step] of steps.entries()) {
      if (index <= first) continue;
      if (step.action === 'state') {
        Object.assign(state, step.patch);
        const before = performance.now();
        ui.updateState({...state}, Object.keys(step.patch));
        const updated = performance.now();
        draw();
        const drawn = performance.now();
        updates.push({step: index, metrics: {'update-cpu-ms': updated - before, 'frame-ms': drawn - updated}});
        frames.push(await capture(index));
      } else if (step.action === 'click') {
        const [x, y] = step.point;
        const ray = new THREE.Raycaster();
        ray.setFromCamera(new THREE.Vector2(x / width * 2 - 1, 1 - y / height * 2), camera);
        const hit = manual ? ui.pickAt(x, y) : ui.pick(ray);
        const observed = hit ? [hit] : [];
        events.push({point: step.point, observed});
        if (JSON.stringify(observed) !== JSON.stringify(step.expect.events)) replayPass = false;
      }
    }

    const input = manual ? {} : {'read-ms': received - readStart, 'parse-ms': parsed - received};
    // Not applicable, not missing: the manual path has no UIL input.
    const reason = 'manual path has no UIL input; MorphUI input read and parse are reported separately';
    const notApplicable = manual ? {'read-ms': reason, 'parse-ms': reason} : {};
    const metrics = {'prepare-ms': prepared - start, 'build-ms': built - start, 'asset-wait-ms': prepared - built,
      'first-draw-ms': firstDraw - start, 'frame-ms': firstDraw - prepared, ...input, nodes, draws};
    const timed = Object.entries(metrics).filter(([key]) => key.endsWith('-ms'));
    const belowTimerResolution = Object.fromEntries(timed.map(([key, value]) => [key, timerResolutionMs == null ? null : value < timerResolutionMs]));
    return {group, flattenStaticWrappers: manual ? null : group === 'pass-on',
      engine: 'threejs', workload, stage: 'display-and-update', prepareStart: 'object-build', initialState: initial, assets, frames, events, replayPass,
      // No logical snapshot and no binding readers: structure, text and images are only compared through pixels.
      // The replay fills one slot; a filled inventory is not measured (the manual path skips culled slots' images).
      unverified: ['text-binding-read', 'image-binding-read', 'logical-structure', 'asset-fallback', 'focus', 'filled-inventory'],
      // Three.js draws a transparent double-sided quad twice; the manual path sets forceSinglePass, so draws differ by this too.
      transparentPasses: manual ? 1 : 2,
      metrics, updates, notApplicable, timerResolutionMs, belowTimerResolution, crossOriginIsolated: globalThis.crossOriginIsolated,
      rendererOptions: {alpha: true, antialias: false, preserveDrawingBuffer: true, pixelRatio: 1},
      measurementReady: false,
      notes: 'Common inventory fixture and first-display replay. The first state step is the initial state; prepare-ms runs from object construction until every started image load has loaded or failed. Frame capture and clicks are outside timings. Within one page, later groups may load images from the browser cache; the runner starts each group in a new browser.'};
  } finally {
    ui?.dispose();
    renderer.dispose();
  }
}

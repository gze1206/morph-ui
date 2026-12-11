import * as THREE from './vendor/three.module.min.js';
import {buildUil} from './builder.js';
import {buildManualWrappers} from './benchmark-manual.js';
import {assetReferences, logicalSnapshot, wrapperCollectorStatus, wrapperSnapshot} from './gh51-wrapper-logical.js';

// One group per call. Cross-process scheduling and preregistration belong to the runner.
export async function measureWrapperGroup(group) {
  if (!['pass-off', 'pass-on', 'manual-optimized'].includes(group)) throw new Error('Unknown wrapper group');
  async function read(path) {
    const response = await fetch(path);
    if (!response.ok) throw new Error(`Fixture ${path}: HTTP ${response.status}`);
    return response.json();
  }
  // The UIL fixture is the MorphUI groups' input. Its no-store read and parse are timed apart from prepare-ms,
  // which starts at object construction for every group; the manual path has no UIL input to read.
  const readStart = performance.now();
  const response = await fetch('/tests/fixtures/phase2/wrappers.json', {cache: 'no-store'});
  if (!response.ok) throw new Error(`Fixture wrappers: HTTP ${response.status}`);
  const text = await response.text();
  const received = performance.now();
  const doc = JSON.parse(text);
  const parsed = performance.now();
  const replay = await read('/tests/fixtures/phase2/replay.json');
  const steps = replay.sequences.find(x => x.id === 'nested-wrappers').steps;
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
  let ui, fresh;
  const build = () => group === 'manual-optimized' ? buildManualWrappers() : buildUil(doc, {flattenStaticWrappers: group === 'pass-on', state: {open: true}});
  try {
    const start = performance.now();
    ui = build();
    scene.add(ui.root);
    const prepared = performance.now();
    renderer.render(scene, camera);
    const gl = renderer.getContext();
    gl.finish();
    const firstDraw = performance.now();
    const pixels = new Uint8Array(width * height * 4);
    gl.readPixels(0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, pixels);
    const digest = await crypto.subtle.digest('SHA-256', pixels);
    const frameSha256 = Array.from(new Uint8Array(digest), n => n.toString(16).padStart(2, '0')).join('');
    const hasPixels = pixels.some((value, index) => index % 4 === 3 && value !== 0);
    const logical = {initial: logicalSnapshot(ui.root)};
    const events = [];
    const state = {open: true};
    let replayPass = true;
    for (const step of steps) {
      if (step.action === 'state') {
        Object.assign(state, step.patch);
        ui.updateState(state, Object.keys(step.patch));
        const visible = ui.getObjectByUilId?.(doc.root.id).visible ?? ui.root.visible;
        if (visible !== step.expect.bindings[0].value) replayPass = false;
      } else if (step.action === 'click') {
        const [x, y] = step.point;
        const ray = new THREE.Raycaster();
        ray.setFromCamera(new THREE.Vector2(x / width * 2 - 1, 1 - y / height * 2), camera);
        const hit = ui.pickAt ? ui.pickAt(x, y) : ui.pick(ray);
        const observed = hit ? [hit] : [];
        events.push({point: step.point, observed});
        if (JSON.stringify(observed) !== JSON.stringify(step.expect.events)) replayPass = false;
      }
    }
    logical.hidden = logicalSnapshot(ui.root);
    // Lookup materializes a folded wrapper as a transparent mesh (GH-10), so it runs after the replay and the hidden
    // snapshot, outside every timing: the measured scene is never changed by it. The initial lookup uses a fresh build in
    // the initial state, which is not drawn.
    const wrappersHidden = wrapperSnapshot(ui, doc);
    if (wrappersHidden) {
      fresh = build();
      logical.wrappers = {initial: wrapperSnapshot(fresh, doc), hidden: wrappersHidden};
    } else logical.wrappers = null;
    // The runner's focus probe places this canvas between two host controls; without the probe there is no slot.
    document.getElementById('gh51-canvas-slot')?.replaceChildren(renderer.domElement);
    const visibleAfterHide = ui.getObjectByUilId?.(doc.root.id).visible ?? ui.root.visible;
    const manual = group === 'manual-optimized';
    const input = manual ? {} : {'read-ms': received - readStart, 'parse-ms': parsed - received};
    // Not applicable, not missing: the manual path has no UIL input. The collector process still reads the fixture for
    // the viewport and root ID before the timed interval, but the manual path does not consume it.
    const reason = 'manual path has no UIL input; MorphUI input read and parse are reported separately';
    const references = assetReferences(doc);
    const status = wrapperCollectorStatus(group, references);
    const notApplicable = {...(manual ? {'read-ms': reason, 'parse-ms': reason} : {}), ...status.notApplicable};
    const unverified = status.unverified;
    const metrics = {'prepare-ms': prepared - start, 'first-draw-ms': firstDraw - start, 'frame-ms': firstDraw - prepared, ...input};
    const belowTimerResolution = Object.fromEntries(Object.entries(metrics).map(([key, value]) =>
      [key, timerResolutionMs == null ? null : value < timerResolutionMs]));
    return {group, flattenStaticWrappers: group === 'manual-optimized' ? null : group === 'pass-on',
      engine: 'threejs', workload: 'wrappers', stage: 'display', prepareStart: 'object-build', frameSha256, hasPixels, events, visibleAfterHide, replayPass, logical,
      assets: {references}, unverified,
      // GH-51 AC-6: the manual path builds only the drawn buttons and offers no UIL lookup for the wrappers (unsupported).
      featureDifferences: status.featureDifferences,
      metrics, notApplicable, timerResolutionMs, belowTimerResolution, crossOriginIsolated: globalThis.crossOriginIsolated,
      rendererOptions: {alpha: true, antialias: false, preserveDrawingBuffer: true, pixelRatio: 1},
      measurementReady: status.measurementReady,
      notes: 'Common fixture and replay; manual path shares one geometry, uses separate materials and direct hit tests. Frame capture, logical snapshots and replay are outside timings. Logical snapshots cover meshes tagged with a UIL ID and non-zero opacity; builder text labels are not in them. The MorphUI groups also look up every UIL node by ID (wrappers included); the manual group has no such lookup.'};
  } finally {
    ui?.dispose();
    fresh?.dispose();
    renderer.dispose();
  }
}

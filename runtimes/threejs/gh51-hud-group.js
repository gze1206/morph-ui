import * as THREE from './vendor/three.module.min.js';
import {buildUil} from './builder.js';
import {buildManualHud, manualHudImageCount} from './benchmark-manual-hud.js';

const fixture = '/tests/fixtures/uil-v1/hud.json';
const assetTimeoutMs = 10000;

function countImages(node) {
  return (node.style?.image ? 1 : 0) + (node.children ?? []).reduce((sum, child) => sum + countImages(child), 0);
}

// One HUD group per call (GH-51 AC-3). Cross-process scheduling and preregistration belong to the runner.
export async function measureHudGroup(group) {
  if (!['pass-off', 'pass-on', 'manual-optimized'].includes(group)) throw new Error('Unknown HUD group');
  const manual = group === 'manual-optimized';
  // The UIL fixture is the MorphUI groups' input. Its no-store read and parse are timed apart from prepare-ms, which
  // starts at object construction for every group. The manual group's process also reads it for the viewport, but
  // the manual path does not use it.
  const readStart = performance.now();
  const response = await fetch(fixture, {cache: 'no-store'});
  if (!response.ok) throw new Error(`Fixture hud: HTTP ${response.status}`);
  const text = await response.text();
  const received = performance.now();
  const doc = JSON.parse(text);
  const parsed = performance.now();
  const replayResponse = await fetch('/tests/fixtures/phase2/replay.json');
  if (!replayResponse.ok) throw new Error(`Fixture replay: HTTP ${replayResponse.status}`);
  const steps = (await replayResponse.json()).sequences.find(x => x.id === 'hud-updates').steps;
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

  // Both paths report every image completion; the group is ready when all images have loaded or failed.
  const expected = manual ? manualHudImageCount : countImages(doc.root);
  const assets = {expected, loaded: 0, failed: 0};
  let settle;
  const settled = new Promise(resolve => { settle = resolve; });
  const progress = () => { if (assets.loaded + assets.failed >= expected) settle(); };
  const loaded = () => { assets.loaded++; progress(); };
  const failed = () => { assets.failed++; progress(); };

  const state = {};
  let ui;
  try {
    const start = performance.now();
    ui = manual
      ? buildManualHud({state: {...state}, onLoad: loaded, onError: failed})
      : buildUil(doc, {flattenStaticWrappers: group === 'pass-on', state: {...state}, assetBase: '/runtimes/', onChange: loaded,
        onDiagnostic: diagnostic => { if (diagnostic.kind === 'image') failed(); }});
    scene.add(ui.root);
    const built = performance.now();
    let timer;
    const timedOut = await Promise.race([settled.then(() => false),
      new Promise(resolve => { timer = setTimeout(() => resolve(true), assetTimeoutMs); })]);
    clearTimeout(timer);
    if (timedOut) throw new Error(`HUD assets did not settle within ${assetTimeoutMs} ms`);
    const prepared = performance.now();
    draw();
    const firstDraw = performance.now();
    let nodes = 0;
    ui.root.traverse(() => nodes++);
    const draws = renderer.info.render.calls;
    const frames = [await capture('first-display')];

    // Replay: state steps are timed and followed by a frame; clicks are checked outside timings.
    const observe = (id, field) => {
      if (manual) return ui.observe(id, field);
      const object = ui.getObjectByUilId(id);
      return field === 'width' ? object.scale.x : field === 'visible' ? object.visible : undefined;
    };
    const updates = [], events = [];
    let replayPass = true;
    for (const [index, step] of steps.entries()) {
      if (step.action === 'state') {
        Object.assign(state, step.patch);
        const before = performance.now();
        ui.updateState({...state}, Object.keys(step.patch));
        const updated = performance.now();
        draw();
        const drawn = performance.now();
        updates.push({step: index, metrics: {'update-cpu-ms': updated - before, 'frame-ms': drawn - updated}});
        frames.push(await capture(index));
        // Text bindings are not readable from the builder; equal frames across groups cover the drawn text.
        // Both paths read width and visibility from scene objects (builder background mesh, manual fill geometry and button mesh).
        for (const binding of step.expect.bindings.filter(x => x.field !== 'text')) {
          if (observe(binding.id, binding.field) !== binding.value) replayPass = false;
        }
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
      engine: 'threejs', workload: 'hud', stage: 'display-and-update', prepareStart: 'object-build', assets, frames, events, replayPass,
      // No logical snapshot: node identity, sibling and draw order, geometry and clip are only compared through pixels.
      unverified: ['text-binding-read', 'logical-structure', 'asset-fallback', 'focus'],
      // Three.js draws a transparent double-sided quad twice; the manual path sets forceSinglePass, so draws differ by this too.
      transparentPasses: manual ? 1 : 2,
      metrics, updates, notApplicable, timerResolutionMs, belowTimerResolution, crossOriginIsolated: globalThis.crossOriginIsolated,
      rendererOptions: {alpha: true, antialias: false, preserveDrawingBuffer: true, pixelRatio: 1},
      measurementReady: false,
      notes: 'Common HUD fixture, images and hud-updates replay from an empty state. prepare-ms runs from object construction until every image has loaded or failed. Frame capture, binding checks and clicks are outside timings. Within one page, later groups may load images from the browser cache; the runner starts each group in a new browser.'};
  } finally {
    ui?.dispose();
    renderer.dispose();
  }
}

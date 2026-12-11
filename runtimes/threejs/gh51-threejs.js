import * as THREE from './vendor/three.module.min.js';
import {buildUil} from './builder.js';
import {validateUil} from './uil-loader.js';
import {collectThreeWorkloads} from './gh51-collector.js';

function makeHost() {
  const renderer = new THREE.WebGLRenderer({alpha: true, preserveDrawingBuffer: true});
  renderer.localClippingEnabled = true;
  renderer.setPixelRatio(1);
  document.body.appendChild(renderer.domElement);
  const scene = new THREE.Scene();
  const state = {};
  let ui, camera;
  function install(doc) {
    const next = buildUil(doc, {state, assetBase: '/runtimes/'});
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
  const [inventory24, inventory100, hud, replacement, replay] = await Promise.all([
    read('/tests/fixtures/inventory/24-6.json'), read('/tests/fixtures/inventory/100-10.json'),
    read('/tests/fixtures/uil-v1/hud.json'), read('/tests/fixtures/uil-v1/replacement.json'),
    read('/tests/fixtures/phase2/replay.json'),
  ]);
  const hudPatches = replay.sequences.find(x => x.id === 'hud-updates').steps.filter(x => x.action === 'state').map(x => x.patch);
  const records = await collectThreeWorkloads({docs: {inventory24, inventory100, hud, ...replacement}, hudPatches,
    replacementState: {gold: '11', open: false}, makeHost});
  return {measurementReady: false, records, assetReadiness: 'unverified: asynchronous image completion is not awaited',
    notes: 'WebGL finish is included in frame-ms; host setup, fetch and image completion are excluded.'};
}

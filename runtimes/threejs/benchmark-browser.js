import * as THREE from './vendor/three.module.min.js';
import {buildUil} from './builder.js';
import {loadUil} from './uil-loader.js';
import {buildManualWrappers} from './benchmark-manual.js';

const groups = [
  ['pass-off', 'pass-on', 'manual-optimized'], ['pass-on', 'manual-optimized', 'pass-off'],
  ['manual-optimized', 'pass-off', 'pass-on'], ['manual-optimized', 'pass-on', 'pass-off'],
  ['pass-on', 'pass-off', 'manual-optimized'], ['pass-off', 'manual-optimized', 'pass-on'],
];
const fixture = '/tests/fixtures/phase2/wrappers.json';
const nextFrame = () => new Promise(resolve => requestAnimationFrame(resolve));

export async function measureWrappers(repetitions) {
  const replay = await (await fetch('/tests/fixtures/phase2/replay.json')).json();
  const steps = replay.sequences.find(sequence => sequence.id === 'nested-wrappers').steps;
  const {document: initial} = await loadUil(fixture);
  const {width, height} = initial.viewport;
  const renderer = new THREE.WebGLRenderer({alpha: true, preserveDrawingBuffer: true});
  renderer.localClippingEnabled = true;
  renderer.setPixelRatio(1);
  renderer.setSize(width, height);
  document.body.insertBefore(renderer.domElement, document.querySelector('#host-after'));
  const gl = renderer.getContext();
  const debugInfo = gl.getExtension('WEBGL_debug_renderer_info');
  const scene = new THREE.Scene();
  const camera = new THREE.OrthographicCamera(0, width, 0, height, -100, 100);
  camera.position.z = 10;
  camera.updateWorldMatrix(true, false);

  function observations(ui) {
    const ray = new THREE.Raycaster();
    const state = {};
    const events = [];
    let event;
    renderer.domElement.onclick = ({clientX, clientY}) => {
      const {left, top} = renderer.domElement.getBoundingClientRect();
      const x = clientX - left;
      const y = clientY - top;
      ray.setFromCamera(new THREE.Vector2(x / width * 2 - 1, 1 - y / height * 2), camera);
      const picked = ui.pickAt ? ui.pickAt(x, y) : ui.pick(ray);
      if (picked) renderer.domElement.dispatchEvent(new CustomEvent('uil-event', {detail: picked}));
    };
    const observe = signal => { event = signal.detail; };
    renderer.domElement.addEventListener('uil-event', observe);
    for (const step of steps) {
      if (step.action === 'state') {
        Object.assign(state, step.patch);
        ui.updateState(state, Object.keys(step.patch));
        const visible = ui.getObjectByUilId?.(initial.root.id).visible ?? ui.root.visible;
        events.push({visible, ok: visible === step.expect.bindings[0].value});
      }
      if (step.action === 'click') {
        event = null;
        const {left, top} = renderer.domElement.getBoundingClientRect();
        const [x, y] = step.point;
        renderer.domElement.dispatchEvent(new MouseEvent('click', {clientX: left + x, clientY: top + y}));
        const observed = event ? [event] : [];
        events.push({point: step.point, events: observed, ok: observed.length === step.expect.events.length &&
          observed.every(({id, event: name}, index) =>
            id === step.expect.events[index].id && name === step.expect.events[index].event)});
      }
    }
    renderer.domElement.onclick = null;
    renderer.domElement.removeEventListener('uil-event', observe);
    return events;
  }

  const blocks = [];
  const warmups = groups.length;
  try {
    for (let block = -warmups; block < repetitions; block++) {
      const order = groups[(block + warmups) % groups.length];
      const samples = [];
      for (const group of order) {
        await nextFrame();
        const start = performance.now();
        const ui = group === 'manual-optimized' ? buildManualWrappers() : buildUil((await loadUil(fixture)).document,
          {flattenStaticWrappers: group === 'pass-on'});
        const prepared = performance.now();
        scene.add(ui.root);
        try {
          await nextFrame();
          const frameStart = performance.now();
          renderer.render(scene, camera);
          gl.finish();
          const end = performance.now();
          const pixels = new Uint8Array(width * height * 4);
          gl.readPixels(0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, pixels);
          const digest = await crypto.subtle.digest('SHA-256', pixels);
          const frameSha256 = Array.from(new Uint8Array(digest), value => value.toString(16).padStart(2, '0')).join('');
          samples.push({status: 'ok', frameSha256, hasPixels: pixels.some((value, index) => index % 4 === 3 && value > 0),
            metrics: {'prepare-ms': prepared - start, 'first-draw-ms': end - start, 'frame-ms': end - frameStart,
              draws: renderer.info.render.calls, objects: ui.root.children.length}, replay: observations(ui)});
        } finally {
          ui.dispose();
        }
      }
      if (block >= 0) blocks.push({order, samples});
    }
    return {workloads: {wrappers: {blocks, conformant: blocks.every(({samples}) => samples.every(sample =>
      sample.hasPixels && sample.frameSha256 === samples[0].frameSha256 && sample.replay.every(observation => observation.ok)))}},
    environment: {three: THREE.REVISION, browser: navigator.userAgent, dpr: devicePixelRatio,
      webgl: gl.getParameter(gl.VERSION), renderer: debugInfo && gl.getParameter(debugInfo.UNMASKED_RENDERER_WEBGL), warmups}};
  } finally {
    renderer.dispose();
  }
}

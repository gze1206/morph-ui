import * as THREE from './vendor/three.module.min.js';
import {loadUil} from './uil-loader.js';
import {buildUil} from './builder.js';

export {buildUil} from './builder.js';

export function mountUil(container, options = {}) {
  return mountUilWithRenderer(container, options, () => new THREE.WebGLRenderer({antialias: true, alpha: true}));
}

export function mountUilWithRenderer(container, options, createRenderer) {
  const renderer = createRenderer();
  renderer.localClippingEnabled = true;
  renderer.setPixelRatio(window.devicePixelRatio || 1);
  renderer.domElement.style.cssText = 'width:100%;height:100%;display:block';
  container.appendChild(renderer.domElement);
  const status = document.createElement('div');
  status.style.cssText = 'position:absolute;right:8px;bottom:8px;background:#222c;color:white;font:12px sans-serif;padding:4px;pointer-events:none';
  if (getComputedStyle(container).position === 'static') container.style.position = 'relative';
  container.appendChild(status);

  const scene = new THREE.Scene();
  const state = Object.create(null);
  let ui, camera, current, lastText, timer;
  let disposed = false;
  let generation = 0;

  function renderDoc(doc, elapsed = 0) {
    if (disposed) return;
    const next = buildUil(doc, {...options, state, onChange: resize, cullTextOutsideViewport: true});
    const {width, height} = doc.viewport;
    const viewCamera = new THREE.OrthographicCamera(0, width, 0, height, -100, 100);
    viewCamera.position.z = 10;
    scene.add(next.root);
    ui?.dispose();
    ui = next;
    camera = viewCamera;
    current = doc;
    status.textContent = `갱신 ${new Date().toLocaleTimeString()} · ${elapsed.toFixed(1)} ms`;
    resize();
  }

  function resize() {
    if (disposed || !current) return;
    const w = container.clientWidth, h = container.clientHeight;
    if (!w || !h) return;
    renderer.setSize(w, h, false);
    const ratio = Math.min(w / current.viewport.width, h / current.viewport.height);
    const vw = current.viewport.width * ratio, vh = current.viewport.height * ratio;
    renderer.setViewport((w - vw) / 2, (h - vh) / 2, vw, vh);
    renderer.setScissor((w - vw) / 2, (h - vh) / 2, vw, vh);
    renderer.setScissorTest(true);
    renderer.render(scene, camera);
  }

  function onClick(event) {
    if (!current) return;
    const rect = renderer.domElement.getBoundingClientRect();
    const ratio = Math.min(rect.width / current.viewport.width, rect.height / current.viewport.height);
    if (!ratio) return;
    const vw = current.viewport.width * ratio, vh = current.viewport.height * ratio;
    const x = event.clientX - rect.left - (rect.width - vw) / 2;
    const y = event.clientY - rect.top - (rect.height - vh) / 2;
    if (x < 0 || y < 0 || x > vw || y > vh) return;
    camera.updateWorldMatrix(true, false);
    const ray = new THREE.Raycaster();
    ray.setFromCamera(new THREE.Vector2(x / vw * 2 - 1, 1 - y / vh * 2), camera);
    const detail = ui.pick(ray);
    if (detail) {
      console.log('uil-event', detail);
      window.dispatchEvent(new CustomEvent('uil-event', {detail}));
    }
  }

  const observer = new ResizeObserver(resize);
  observer.observe(container);
  renderer.domElement.addEventListener('click', onClick);

  async function refresh() {
    if (disposed) return;
    const id = ++generation, start = performance.now();
    try {
      const result = await loadUil(options.url);
      if (disposed || id !== generation || result.text === lastText) return;
      renderDoc(result.document, performance.now() - start);
      lastText = result.text;
    } catch (error) {
      console.warn('UIL 로드 실패:', error);
    }
  }

  function dispose() {
    if (disposed) return;
    disposed = true;
    clearInterval(timer);
    observer.disconnect();
    renderer.domElement.removeEventListener('click', onClick);
    ui?.dispose();
    renderer.dispose();
    renderer.domElement.remove();
    status.remove();
  }

  try {
    if (options.document) renderDoc(options.document);
    if (options.url) {
      refresh();
      if (options.watch) timer = setInterval(refresh, 400);
    }
  } catch (error) {
    dispose();
    throw error;
  }

  return {
    setDocument(doc, elapsed) {
      if (disposed) return;
      renderDoc(doc, elapsed);
      // In-flight refreshes refer to the document used before this replacement.
      generation++;
      lastText = undefined;
    },
    refresh,
    setState(partial) {
      if (!partial || typeof partial !== 'object' || Array.isArray(partial)) throw new TypeError('state must be an object');
      Object.assign(state, partial);
      ui?.updateState(state, Object.keys(partial));
      resize();
    },
    getState() { return {...state}; },
    dispose,
  };
}



import * as THREE from '../runtimes/threejs/vendor/three.module.min.js';
import { buildUil } from '../runtimes/threejs/builder.js';

const demoState = Object.assign(Object.create(null), {
  hp: 72, hpRatio: 0.72, gold: 125, stage: 3, inventoryButtonVisible: true,
  sortLabel: '이름순', detail: '모험가의 장비', goldText: '125 G',
});

for (let index = 0; index < 24; index++) {
  const items = ['sword', 'armor', 'potion', 'ring'];
  demoState['slotFrame' + index] = '../games/assets/ui/rarity/small-common.png';
  demoState['slotIcon' + index] = '../games/assets/items/' + items[index % items.length] + '.png';
  demoState['slotQty' + index] = index % 5 + 1;
}

export function createPreview(container) {
  const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true });
  renderer.localClippingEnabled = true;
  renderer.setPixelRatio(1);
  renderer.domElement.setAttribute('aria-label', 'Three.js UIL 미리 보기');
  container.append(renderer.domElement);
  const scene = new THREE.Scene();
  let active;

  function draw() {
    if (!active) return;
    const scale = Math.min(1, 1280 / Math.max(container.clientWidth, container.clientHeight));
    const width = Math.max(1, Math.floor(container.clientWidth * scale));
    const height = Math.max(1, Math.floor(container.clientHeight * scale));
    const fit = Math.min(width / active.width, height / active.height);
    const viewWidth = fit * active.width;
    const viewHeight = fit * active.height;
    renderer.setSize(width, height, false);
    renderer.setScissorTest(false);
    renderer.clear();
    renderer.setViewport((width - viewWidth) / 2, (height - viewHeight) / 2, viewWidth, viewHeight);
    renderer.render(scene, active.camera);
  }

  const observer = new ResizeObserver(draw);
  observer.observe(container);

  return {
    show(document) {
      const { width, height } = document.viewport;
      const camera = new THREE.OrthographicCamera(0, width, 0, height, -100, 100);
      camera.position.z = 10;
      const next = buildUil(document, {
        state: demoState,
        assetBase: new URL('./', import.meta.url).href,
        cullTextOutsideViewport: true,
        onChange: draw,
        onDiagnostic: () => {},
      });
      active?.ui.dispose();
      active = { ui: next, camera, width, height };
      scene.add(next.root);
      draw();
    },
  };
}

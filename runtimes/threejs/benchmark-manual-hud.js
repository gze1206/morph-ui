import * as THREE from './vendor/three.module.min.js';

// Hand-written Three.js HUD for the common hud fixture (GH-51 AC-3). It uses the same images, layout, initial state,
// replay and completion condition as the MorphUI groups, without a UIL document. Optimizations:
// - one shared unit quad for color and text meshes, and no meshes for transparent wrappers or empty text;
// - each image loaded once; nine-slice vertices computed once, and only the health fill's positions rewritten;
// - text canvases redrawn only when their text changes; clicks tested against the button rectangle;
// - one draw pass per transparent quad instead of Three.js's two-pass double-sided default.
// Not done: texture atlas, merged geometry or instancing, so every image is still its own draw call.
const asset = name => `/games/assets/ui/${name}.png`;
// Rectangles copied from the compiled hud.json layout (absolute positions); frame hashes catch a drift.
const images = [
  {key: 'portrait', file: 'hero-portrait', rect: [20, 23.47222222222222, 125, 118.05555555555556]},
  {key: 'frame', file: 'health-bar', rect: [140, 12, 500, 160], slice: [70, 75, 70, 75]},
  {key: 'fill', file: 'health-fill', rect: [218, 74, 345, 28], slice: [10, 9, 10, 9], id: 'hud/i0/nhealth/nhealth-fill'},
  {key: 'gold', file: 'gold', rect: [1476, 37.6, 60, 52.8]},
  {key: 'button', file: 'button', rect: [1520, 856, 360, 200], slice: [75, 65, 75, 65], id: 'hud/i0/ninventory'},
  {key: 'corner', file: 'corner', rect: [1860, 1020, 52, 52]},
];
const labels = [
  {key: 'hp', id: 'hud/i0/nhealth/nhp', rect: [280, 28, 210, 32], color: '#FFFFFF', size: 30, text: state => `HP ${state.hp ?? ''} / 100`},
  {key: 'gold', id: 'hud/i0/nresources/ngold', rect: [1546, 34, 300, 45], color: '#FFE59A', size: 34, text: state => `골드 ${state.gold ?? ''} G`},
  {key: 'stage', id: 'hud/i0/nresources/nstage', rect: [1546, 84, 300, 40], color: '#FFFFFF', size: 30, text: state => `스테이지 ${state.stage ?? ''}`},
  {key: 'button', id: 'hud/i0/ninventory/i0', rect: [1520, 956, 360, 40], color: '#FFFFFF', size: 30, center: true, text: () => '인벤토리 [I]'},
];
export const manualHudImageCount = images.length;
// Paint order matches the fixture's tree order.
const paint = ['image:portrait', 'image:frame', 'image:fill', 'label:hp', 'panel:resources', 'image:gold', 'label:gold', 'label:stage',
  'image:button', 'label:button', 'image:corner'];
const buttonRect = [1520, 856, 1880, 1056];
const fillWidth = 345;

// Three.js draws transparent double-sided meshes in two passes (back, then front). A flat quad covers the same pixels
// in either pass, so one pass suffices.
function material(options) {
  return new THREE.MeshBasicMaterial({transparent: true, depthTest: false, depthWrite: false, side: THREE.DoubleSide, forceSinglePass: true, ...options});
}

// Same axis rule as the UIL runtimes: shrink both slices when they exceed the source or the target size.
function axis(size, source, start, end) {
  const sum = start + end;
  const sourceScale = sum > source && sum ? source / sum : 1;
  start *= sourceScale; end *= sourceScale;
  const scale = start + end > size && start + end ? size / (start + end) : 1;
  return {positions: [0, start * scale, size - end * scale, size], uv: [0, start / source, 1 - end / source, 1]};
}

function sliceVertices(target, [left, top, width, height], texture, [l, t, r, b]) {
  const sx = axis(width, texture.image.width, l, r), sy = axis(height, texture.image.height, t, b);
  for (let row = 0, i = 0; row < 4; row++) {
    for (let col = 0; col < 4; col++, i += 3) {
      target[i] = left + sx.positions[col]; target[i + 1] = top + sy.positions[row]; target[i + 2] = 0;
    }
  }
  return {sx, sy};
}

export function buildManualHud({state = {}, onLoad = () => {}, onError = () => {}} = {}) {
  const root = new THREE.Group();
  const quad = new THREE.PlaneGeometry(1, 1);
  const loader = new THREE.TextureLoader();
  const resources = [quad];
  const meshes = {};
  const textCache = {};
  let current = {...state};
  let fillGeometry = null;
  let disposed = false;

  paint.forEach((entry, order) => {
    const [kind, key] = entry.split(':');
    if (kind === 'panel') {
      const fill = material({color: '#172321', opacity: 0xe8 / 255});
      const mesh = new THREE.Mesh(quad, fill);
      mesh.position.set(1460 + 215, 24 + 62.5, 0);
      mesh.scale.set(430, 125, 1);
      mesh.renderOrder = order;
      resources.push(fill);
      root.add(mesh);
    } else if (kind === 'label') {
      const spec = labels.find(x => x.key === key);
      const [left, top, width, height] = spec.rect;
      const canvas = document.createElement('canvas');
      canvas.width = Math.ceil(width);
      canvas.height = Math.ceil(height);
      const ctx = canvas.getContext('2d');
      const texture = new THREE.CanvasTexture(canvas);
      texture.colorSpace = THREE.SRGBColorSpace;
      texture.flipY = false;
      const ink = material({map: texture});
      const mesh = new THREE.Mesh(quad, ink);
      mesh.position.set(left + width / 2, top + height / 2, 0);
      mesh.scale.set(width, height, 1);
      mesh.renderOrder = order;
      resources.push(texture, ink);
      root.add(mesh);
      meshes[`label:${key}`] = mesh;
      mesh.userData.uilId = spec.id;
      mesh.userData.draw = text => {
        if (textCache[key] === text) return;
        textCache[key] = text;
        ctx.clearRect(0, 0, canvas.width, canvas.height);
        ctx.save();
        ctx.beginPath();
        ctx.rect(0, 0, width, height);
        ctx.clip();
        ctx.fillStyle = spec.color;
        ctx.globalAlpha = 1;
        ctx.font = `${spec.size}px sans-serif`;
        ctx.textAlign = spec.center ? 'center' : 'left';
        ctx.textBaseline = spec.center ? 'middle' : 'top';
        ctx.fillText(text, spec.center ? width / 2 : 0, spec.center ? height / 2 : 0);
        ctx.restore();
        texture.needsUpdate = true;
      };
      mesh.userData.draw(spec.text(current));
    } else {
      const spec = images.find(x => x.key === key);
      const geometry = new THREE.BufferGeometry();
      const mesh = new THREE.Mesh(geometry, material({color: '#ffffff', opacity: 1}));
      mesh.renderOrder = order;
      mesh.visible = false;
      resources.push(geometry, mesh.material);
      root.add(mesh);
      meshes[`image:${key}`] = mesh;
      if (spec.id) mesh.userData.uilId = spec.id;
      loader.load(asset(spec.file), texture => {
        if (disposed) { texture.dispose(); return; }
        texture.magFilter = THREE.NearestFilter;
        texture.minFilter = THREE.NearestFilter;
        texture.colorSpace = THREE.SRGBColorSpace;
        resources.push(texture);
        const positions = new Float32Array(48);
        const rect = key === 'fill' ? [...spec.rect.slice(0, 2), fillWidth * ratio(current.hpRatio), spec.rect[3]] : spec.rect;
        const {sx, sy} = sliceVertices(positions, rect, texture, spec.slice ?? [0, 0, 0, 0]);
        const uvs = [], indices = [];
        for (let row = 0; row < 4; row++) for (let col = 0; col < 4; col++) uvs.push(sx.uv[col], 1 - sy.uv[row]);
        for (let row = 0; row < 3; row++) {
          for (let col = 0; col < 3; col++) {
            const i = row * 4 + col;
            indices.push(i, i + 4, i + 1, i + 1, i + 4, i + 5);
          }
        }
        geometry.setAttribute('position', new THREE.BufferAttribute(positions, 3));
        geometry.setAttribute('uv', new THREE.Float32BufferAttribute(uvs, 2));
        geometry.setIndex(indices);
        geometry.computeBoundingSphere();
        mesh.material.map = texture;
        mesh.material.needsUpdate = true;
        if (key === 'fill') fillGeometry = {geometry, texture, spec};
        mesh.visible = key === 'button' ? buttonVisible() : true;
        onLoad(key);
      }, undefined, error => { if (!disposed) onError(key, error); });
    }
  });

  function ratio(value) {
    return typeof value === 'number' && Number.isFinite(value) ? Math.max(0, Math.min(1, value)) : 1;
  }
  function buttonVisible() {
    return current.inventoryButtonVisible == null ? true : Boolean(current.inventoryButtonVisible);
  }
  function fillCurrentWidth() {
    return fillWidth * ratio(current.hpRatio);
  }

  return {
    root,
    updateState(snapshot, keys) {
      if (disposed) return;
      current = snapshot;
      for (const key of keys) {
        if (key === 'hp') meshes['label:hp'].userData.draw(labels[0].text(current));
        else if (key === 'gold') meshes['label:gold'].userData.draw(labels[1].text(current));
        else if (key === 'stage') meshes['label:stage'].userData.draw(labels[2].text(current));
        else if (key === 'hpRatio' && fillGeometry) {
          const {geometry, texture, spec} = fillGeometry;
          const attribute = geometry.getAttribute('position');
          sliceVertices(attribute.array, [spec.rect[0], spec.rect[1], fillCurrentWidth(), spec.rect[3]], texture, spec.slice);
          attribute.needsUpdate = true;
          geometry.computeBoundingSphere();
        } else if (key === 'inventoryButtonVisible') {
          const visible = buttonVisible();
          meshes['label:button'].visible = visible;
          if (meshes['image:button'].material.map) meshes['image:button'].visible = visible;
        }
      }
    },
    // Observed values for the replay expectations, read from the scene rather than from the state.
    observe(id, field) {
      if (id === 'hud/i0/nhealth/nhealth-fill' && field === 'width') {
        const mesh = meshes['image:fill'];
        if (!mesh.material.map) return undefined;
        const positions = mesh.geometry.getAttribute('position').array;
        return positions[9] - positions[0];
      }
      if (id === 'hud/i0/ninventory' && field === 'visible') return meshes['image:button'].material.map ? meshes['image:button'].visible : undefined;
      if (field === 'text') {
        const spec = labels.find(x => x.id === id);
        return spec ? textCache[spec.key] : undefined;
      }
      return undefined;
    },
    pickAt(x, y) {
      const [left, top, right, bottom] = buttonRect;
      return buttonVisible() && x >= left && x < right && y >= top && y < bottom ? {id: 'hud/i0/ninventory', event: 'toggleInventory'} : null;
    },
    dispose() {
      disposed = true;
      root.removeFromParent();
      root.clear();
      for (const resource of resources) resource.dispose();
    },
  };
}

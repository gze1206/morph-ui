import * as THREE from './vendor/three.module.min.js';

// Hand-written Three.js inventory popup for the common inventory 24 and 100 fixtures (GH-51 AC-3). It uses the same
// images, layout, state, replay and completion condition as the MorphUI groups, without a UIL document.
// Optimizations:
// - every slot's empty frame and tile are two instanced meshes (one draw each) instead of two meshes per slot;
// - slots entirely outside the clipped grid viewport get no instance; clicks still use the clip rectangle;
// - one shared unit quad for colored rectangles and text, and no meshes for transparent wrappers or empty text;
// - one draw pass per transparent quad instead of Three.js's two-pass double-sided default;
// - text canvases redrawn only when their text changes; clicks tested against rectangles.
// Not done: icon atlas or batching, so each icon or rarity frame is still its own draw call.
const screen = {width: 1280, height: 720};
const slot = 44, pitch = 50, border = 3;
const maxViewportHeight = 382;
const variants = {24: {columns: 6}, 100: {columns: 10}};
const button = '#42516A';
const ids = {
  sort: index => `inventory/i0/npopup/nsort-options/nsort-${index}`,
  use: 'inventory/i0/npopup/ndetails/nuse',
  slot: index => `inventory/i0/npopup/ngrid-viewport/nslots/nslot-${index}`,
};

// Popup layout for this screen: a centered popup around a grid viewport of `columns` slots.
export function manualInventoryLayout(count) {
  const {columns} = variants[count];
  const rows = Math.ceil(count / columns);
  const viewport = {width: columns * pitch, height: Math.min(rows * pitch, maxViewportHeight)};
  // Hand-copied from the inventory fixtures' popup rules at 1280x720 (frames are compared, so a drift fails):
  // 48 px frame padding on each side, a 438 px minimum width that fits the detail row, the grid viewport 251 px
  // below the popup top (title, sort row, direction and detail rows) and 55 px of bottom frame below it.
  const popup = {width: Math.max(viewport.width + 96, 438), height: 251 + viewport.height + 55};
  popup.x = (screen.width - popup.width) / 2;
  popup.y = (screen.height - popup.height) / 2;
  const center = width => popup.x + (popup.width - width) / 2;
  return {
    count, columns, popup,
    title: [center(250), popup.y + 60, 250, 32],
    sort: [[center(226), popup.y + 110, 110, 32], [center(226) + 116, popup.y + 110, 110, 32]],
    direction: [center(250), popup.y + 160, 250, 25],
    detail: [center(296), popup.y + 203, 200, 30],
    use: [center(296) + 206, popup.y + 203, 90, 30],
    viewport: [center(viewport.width), popup.y + 251, viewport.width, viewport.height],
  };
}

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

function slicedGeometry([left, top, width, height], texture, [l, t, r, b]) {
  const sx = axis(width, texture.image.width, l, r), sy = axis(height, texture.image.height, t, b);
  const vertices = [], uvs = [], indices = [];
  for (let row = 0; row < 4; row++) {
    for (let col = 0; col < 4; col++) {
      vertices.push(left + sx.positions[col], top + sy.positions[row], 0);
      uvs.push(sx.uv[col], 1 - sy.uv[row]);
    }
  }
  for (let row = 0; row < 3; row++) {
    for (let col = 0; col < 3; col++) {
      const i = row * 4 + col;
      indices.push(i, i + 4, i + 1, i + 1, i + 4, i + 5);
    }
  }
  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute('position', new THREE.Float32BufferAttribute(vertices, 3));
  geometry.setAttribute('uv', new THREE.Float32BufferAttribute(uvs, 2));
  geometry.setIndex(indices);
  geometry.computeBoundingSphere();
  return geometry;
}

function clipPlanes([left, top, width, height]) {
  return [
    new THREE.Plane(new THREE.Vector3(1, 0, 0), -left),
    new THREE.Plane(new THREE.Vector3(-1, 0, 0), left + width),
    new THREE.Plane(new THREE.Vector3(0, 1, 0), -top),
    new THREE.Plane(new THREE.Vector3(0, -1, 0), top + height),
  ];
}

const inside = (x, y, [left, top, width, height]) => x >= left && x < left + width && y >= top && y < top + height;

export function buildManualInventory(count, {state = {}, assetBase = '/runtimes/', onLoad = () => {}, onError = () => {}} = {}) {
  if (!variants[count]) throw new Error('Unknown inventory size');
  const layout = manualInventoryLayout(count);
  const root = new THREE.Group();
  const quad = new THREE.PlaneGeometry(1, 1);
  const loader = new THREE.TextureLoader();
  const resources = new Set([quad]);
  const clip = clipPlanes(layout.viewport);
  const grid = {x: layout.viewport[0] + border, y: layout.viewport[1] + border};
  const slotRect = index => [grid.x + (index % layout.columns) * pitch, grid.y + Math.floor(index / layout.columns) * pitch, slot, slot];
  const visibleSlot = index => {
    const [x, y] = slotRect(index);
    const [, top, , height] = layout.viewport;
    return y - border < top + height && y + slot + border > top;
  };
  let order = 0, current = {...state}, disposed = false, loads = 0;

  function add(mesh) {
    mesh.renderOrder = order++;
    root.add(mesh);
    return mesh;
  }
  function rectangle([left, top, width, height], color) {
    const fill = material({color});
    resources.add(fill);
    const mesh = new THREE.Mesh(quad, fill);
    mesh.position.set(left + width / 2, top + height / 2, 0);
    mesh.scale.set(width, height, 1);
    return add(mesh);
  }
  function label([left, top, width, height], {color = '#FFFFFF', size = 16, align = 'left', valign = 'top'}) {
    const canvas = document.createElement('canvas');
    canvas.width = Math.ceil(width);
    canvas.height = Math.ceil(height);
    const ctx = canvas.getContext('2d');
    const texture = new THREE.CanvasTexture(canvas);
    texture.colorSpace = THREE.SRGBColorSpace;
    texture.flipY = false;
    const ink = material({map: texture});
    resources.add(texture); resources.add(ink);
    const mesh = new THREE.Mesh(quad, ink);
    mesh.position.set(left + width / 2, top + height / 2, 0);
    mesh.scale.set(width, height, 1);
    add(mesh);
    let last = null;
    return text => {
      if (text === last) return;
      last = text;
      ctx.clearRect(0, 0, canvas.width, canvas.height);
      ctx.save();
      ctx.beginPath();
      ctx.rect(0, 0, width, height);
      ctx.clip();
      ctx.fillStyle = color;
      ctx.font = `${size}px sans-serif`;
      ctx.textAlign = align;
      ctx.textBaseline = valign;
      ctx.fillText(text, align === 'center' ? width / 2 : 0, valign === 'middle' ? height / 2 : 0);
      ctx.restore();
      texture.needsUpdate = true;
    };
  }
  // An image slot keeps its paint order; a new path replaces the previous texture.
  function imageSlot(rect, slice, clipped) {
    const renderOrder = order++;
    let mesh = null, version = 0, path = null;
    const release = () => {
      if (!mesh) return;
      mesh.removeFromParent();
      for (const resource of [mesh.geometry, mesh.material, mesh.material.map]) { resource.dispose(); resources.delete(resource); }
      mesh = null;
    };
    return next => {
      if (next === path) return;
      path = next;
      const mine = ++version;
      release();
      if (!next) return;
      loads++;
      const url = new URL(next, new URL(assetBase, document.baseURI)).href;
      loader.load(url, texture => {
        if (disposed || mine !== version) { texture.dispose(); return; }
        texture.magFilter = THREE.NearestFilter;
        texture.minFilter = THREE.NearestFilter;
        texture.colorSpace = THREE.SRGBColorSpace;
        const fill = material({map: texture, color: '#ffffff', opacity: 1, clippingPlanes: clipped ? clip : null});
        mesh = new THREE.Mesh(slicedGeometry(rect, texture, slice), fill);
        mesh.renderOrder = renderOrder;
        for (const resource of [mesh.geometry, fill, texture]) resources.add(resource);
        root.add(mesh);
        onLoad(url);
      }, undefined, error => { if (!disposed && mine === version) onError(url, error); });
    };
  }

  const {popup} = layout;
  imageSlot([popup.x, popup.y, popup.width, popup.height], [43, 60, 43, 55], false)('../games/assets/ui/panel-frame-small.png');
  label(layout.title, {color: '#FFE5A0', size: 24, align: 'center'})('인벤토리');
  for (const [index, text] of ['이름순', '수량순'].entries()) {
    rectangle(layout.sort[index], button);
    label(layout.sort[index], {align: 'center', valign: 'middle'})(text);
  }
  const direction = label(layout.direction, {align: 'center'});
  const detail = label(layout.detail, {});
  rectangle(layout.use, button);
  label(layout.use, {align: 'center', valign: 'middle'})('사용');

  // Opaque, non-overlapping per-slot rectangles: grouping them by kind keeps the pixels of the per-slot paint order.
  const visible = Array.from({length: count}, (_, index) => index).filter(visibleSlot);
  for (const [color, inset] of [['#465463', -border], ['#202934', 0]]) {
    const fill = material({color, clippingPlanes: clip});
    resources.add(fill);
    const mesh = new THREE.InstancedMesh(quad, fill, visible.length);
    const matrix = new THREE.Matrix4();
    visible.forEach((index, instance) => {
      const [x, y] = slotRect(index);
      const size = slot - 2 * inset;
      matrix.makeScale(size, size, 1).setPosition(x + inset + size / 2, y + inset + size / 2, 0);
      mesh.setMatrixAt(instance, matrix);
    });
    mesh.instanceMatrix.needsUpdate = true;
    mesh.computeBoundingSphere();
    add(mesh);
  }
  const icons = new Map(), frames = new Map();
  for (const index of visible) {
    const [x, y] = slotRect(index);
    icons.set(index, imageSlot([x + 6, y + 6, 32, 32], [0, 0, 0, 0], true));
    frames.set(index, imageSlot([x - border, y - border, slot + 2 * border, slot + 2 * border], [16, 16, 16, 16], true));
  }

  function apply(keys) {
    for (const key of keys) {
      if (key === 'sortLabel') direction(String(current.sortLabel ?? ''));
      else if (key === 'detail') detail(String(current.detail ?? ''));
      const image = /^slot(Icon|Frame)(\d+)$/.exec(key);
      if (image) {
        const value = current[key];
        (image[1] === 'Icon' ? icons : frames).get(Number(image[2]))?.(typeof value === 'string' && value ? value : null);
      }
    }
  }
  apply(['sortLabel', 'detail', ...Object.keys(current).filter(key => /^slot(Icon|Frame)\d+$/.test(key))]);

  return {
    root,
    get loads() { return loads; },
    updateState(snapshot, keys) {
      if (disposed) return;
      current = snapshot;
      apply(keys);
    },
    pickAt(x, y) {
      for (const index of [1, 0]) if (inside(x, y, layout.sort[index])) return {id: ids.sort(index), event: index ? 'sort:quantity' : 'sort:name'};
      if (inside(x, y, layout.use)) return {id: ids.use, event: 'inventory.use'};
      if (!inside(x, y, layout.viewport)) return null;
      for (let index = count - 1; index >= 0; index--) {
        if (inside(x, y, slotRect(index))) return {id: ids.slot(index), event: `inventory.select.${index}`};
      }
      return null;
    },
    dispose() {
      disposed = true;
      root.removeFromParent();
      root.clear();
      for (const resource of resources) resource.dispose();
      resources.clear();
    },
  };
}

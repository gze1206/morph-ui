import * as THREE from './vendor/three.module.min.js';

// Fixed, ancestor-clipped rectangles for the common nested-wrappers fixture.
const buttons = [
  {left: 5.25, top: 9, right: 29.25, bottom: 29, color: 0xff0000, opacity: 1, name: 'lower'},
  {left: 13.25, top: 11, right: 33, bottom: 31, color: 0x0000ff, opacity: 128 / 255, name: 'upper'},
];

export function buildManualWrappers() {
  const root = new THREE.Group();
  const geometry = new THREE.PlaneGeometry(1, 1);
  for (const [order, {left, top, right, bottom, color, opacity, name}] of buttons.entries()) {
    const material = new THREE.MeshBasicMaterial({color, opacity, transparent: true, depthTest: false,
      depthWrite: false, side: THREE.DoubleSide});
    const mesh = new THREE.Mesh(geometry, material);
    mesh.position.set((left + right) / 2, (top + bottom) / 2, 0);
    mesh.scale.set(right - left, bottom - top, 1);
    mesh.renderOrder = order;
    mesh.userData.uilId = `example/outer/inner/${name}`;
    root.add(mesh);
  }
  return {
    root,
    updateState(state) {
      root.visible = state.open !== false;
    },
    pickAt(x, y) {
      if (!root.visible) return null;
      const button = buttons.findLast(({left, top, right, bottom}) =>
        x >= left && x < right && y >= top && y < bottom);
      return button ? {id: `example/outer/inner/${button.name}`, event: `${button.name}.click`} : null;
    },
    dispose() {
      root.removeFromParent();
      for (const mesh of root.children) mesh.material.dispose();
      root.clear();
      geometry.dispose();
    },
  };
}

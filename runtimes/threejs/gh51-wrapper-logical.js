// Drawn-node view of a wrapper group for GH-51 AC-9. It reads meshes tagged with a UIL ID,
// so builder and manual paths are compared by what they would paint, not by how they build it.
const round = value => Math.round(value * 1e6) / 1e6;

function clipBounds(planes) {
  let left = -Infinity, top = -Infinity, right = Infinity, bottom = Infinity;
  for (const {normal, constant} of planes ?? []) {
    if (normal.x === 1 && normal.y === 0) left = Math.max(left, -constant);
    else if (normal.x === -1 && normal.y === 0) right = Math.min(right, constant);
    else if (normal.y === 1 && normal.x === 0) top = Math.max(top, -constant);
    else if (normal.y === -1 && normal.x === 0) bottom = Math.min(bottom, constant);
    else throw new Error('Unsupported clipping plane');
  }
  return {left, top, right, bottom};
}

function visibleFrom(object, root) {
  for (let node = object; node; node = node === root ? null : node.parent) if (!node.visible) return false;
  return true;
}

// Coordinates are root-local. Only meshes with a UIL ID and non-zero opacity count as drawn.
// Geometry comes from each mesh's own position and scale, so tagged meshes must be direct children
// of the root, and draw order comes from renderOrder alone, so drawn meshes must not tie.
export function logicalSnapshot(root) {
  const drawn = [];
  root.traverse(object => {
    if (object === root || !object.userData?.uilId || !(object.material?.opacity > 0)) return;
    if (object.parent !== root) throw new Error(`Tagged mesh ${object.userData.uilId} is not a direct child of the root`);
    drawn.push(object);
  });
  drawn.sort((a, b) => a.renderOrder - b.renderOrder);
  for (let i = 1; i < drawn.length; i++) {
    if (drawn[i].renderOrder === drawn[i - 1].renderOrder) throw new Error(`Drawn meshes share render order ${drawn[i].renderOrder}`);
  }
  return drawn.map((mesh, order) => {
    const clip = clipBounds(mesh.material.clippingPlanes);
    const halfX = mesh.scale.x / 2, halfY = mesh.scale.y / 2;
    const rect = [Math.max(mesh.position.x - halfX, clip.left), Math.max(mesh.position.y - halfY, clip.top),
      Math.min(mesh.position.x + halfX, clip.right), Math.min(mesh.position.y + halfY, clip.bottom)].map(round);
    return {id: mesh.userData.uilId, order, rect, visible: visibleFrom(mesh, root),
      color: mesh.material.color.getHexString(), opacity: round(mesh.material.opacity)};
  });
}

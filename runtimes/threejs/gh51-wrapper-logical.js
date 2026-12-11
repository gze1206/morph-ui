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

// Every UIL node in document order, looked up by ID: the two MorphUI groups' view of drawn and non-drawn nodes alike.
// Lookup materializes a folded wrapper as a transparent mesh (GH-10), so call it after the frame is captured. Rects are
// unclipped and root-local; `clip` is the inherited clip rectangle or null. A group without UIL lookup returns null.
export function wrapperSnapshot(ui, doc) {
  if (typeof ui?.getObjectByUilId !== 'function') return null;
  const rows = [];
  const visit = (node, parent) => {
    const mesh = ui.getObjectByUilId(node.id);
    if (!mesh) throw new Error(`No object for UIL ID ${node.id}`);
    if (mesh.parent !== ui.root) throw new Error(`Object ${node.id} is not a direct child of the root`);
    const planes = mesh.material?.clippingPlanes;
    const clip = planes?.length ? clipBounds(planes) : null;
    const halfX = mesh.scale.x / 2, halfY = mesh.scale.y / 2;
    rows.push({id: node.id, parent, order: mesh.renderOrder,
      rect: [mesh.position.x - halfX, mesh.position.y - halfY, mesh.position.x + halfX, mesh.position.y + halfY].map(round),
      clip: clip && [clip.left, clip.top, clip.right, clip.bottom].map(round), visible: visibleFrom(mesh, ui.root), opacity: round(mesh.material.opacity)});
    for (const child of node.children ?? []) visit(child, node.id);
  };
  visit(doc.root, null);
  return rows;
}

// GH-51 AC-6 AC-9 AC-16: what one wrapper collector can say on its own. The wrapper identity, sibling order, geometry and
// clip are confirmed only by comparing the pass-off and pass-on lookups (compareWrapperGroups), so every group lists them
// as unverified and no collector is ready alone. Focus is not on the measured path: the collector installs the tree into
// the scene directly, without mountUil input and focus wiring. The manual path offers no UIL lookup; that is recorded as an
// unsupported feature (AC-6), not added to the manual path, since it would change what is measured.
export const gh51CrossGroupWrapperItems = ['non-drawn-wrapper-identity', 'non-drawn-wrapper-sibling-order', 'non-drawn-wrapper-geometry-and-clip'];
export function wrapperCollectorStatus(group, references) {
  if (!['pass-off', 'pass-on', 'manual-optimized'].includes(group)) throw new Error('Unknown wrapper group');
  const unverified = [...gh51CrossGroupWrapperItems, ...(references.length ? ['asset-fallback'] : [])];
  const notApplicable = {focus: 'the collector installs the tree into the scene directly; mountUil input and focus wiring is not on the measured path',
    ...(references.length ? {} : {'asset-fallback': 'the wrapper fixture references no image, so no asset loads or falls back'})};
  const featureDifferences = group === 'manual-optimized' ? [{feature: 'non-drawn-wrapper-lookup', status: 'unsupported'}] : [];
  return {unverified, notApplicable, featureDifferences, measurementReady: unverified.length === 0};
}

// Image paths a UIL document can load (style.image, and bindings that name an image). Asset and fallback comparison
// applies only when this is not empty.
export function assetReferences(doc) {
  const found = [];
  const visit = node => {
    if (node.style?.image) found.push(node.style.image);
    if (node.bind?.image) found.push(`bind:${node.bind.image}`);
    for (const child of node.children ?? []) visit(child);
  };
  visit(doc.root);
  return found;
}

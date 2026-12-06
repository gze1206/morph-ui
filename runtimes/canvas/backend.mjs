import { validateUil } from '../threejs/uil-loader.js';

// Experimental internal prototype. This is not a stable public API.
const failure = (code, field, cause, nodeId = null) => ({
  ok: false,
  diagnostic: { code, severity: 'error', nodeId, field, cause },
});
const errorCause = error => String(error?.message ?? error);

function validate(document) {
  if (document === null || typeof document !== 'object' || Array.isArray(document)) {
    return failure('invalid-document', 'document', 'Document must be an object.');
  }
  if (document.version !== 1) return failure('unsupported-version', 'version', String(document.version));
  try {
    validateUil(document);
    function unsupported(node) {
      if (!Array.isArray(node.children)) return failure('invalid-document', 'children', 'Children must be an array.', node.id);
      const field = node.kind === 'icon' ? 'icon'
        : node.style?.image != null ? 'style.image'
        : node.style?.imageSlice != null ? 'style.imageSlice'
        : node.style?.imageTint != null ? 'style.imageTint'
        : node.bind?.image != null ? 'bind.image'
        : node.bind?.text != null ? 'bind.text'
        : node.text ? 'text'
        : node.events && (node.kind !== 'button' || Object.keys(node.events).some(key => key !== 'click')) ? 'events'
        : null;
      if (field) return failure('unsupported-feature', field, 'Canvas prototype does not support this field.', node.id);
      for (const child of node.children || []) {
        const issue = unsupported(child);
        if (issue) return issue;
      }
      return null;
    }
    const issue = unsupported(document.root);
    if (issue) return issue;
    return null;
  } catch (error) {
    return failure('invalid-document', 'document', errorCause(error));
  }
}

function snapshot(document) {
  let copy;
  try { copy = structuredClone(document); }
  catch (error) { return failure('invalid-document', 'document', errorCause(error)); }
  const problem = validate(copy);
  return problem || { ok: true, document: copy };
}

export function createCanvasBackend(document, { context, required = [] } = {}) {
  const candidate = snapshot(document);
  if (!candidate.ok) return candidate;
  if (!context || typeof context !== 'object') return failure('invalid-host', 'context', 'A Canvas context is required.');
  if (!Array.isArray(required)) return failure('invalid-capabilities', 'capability', 'Required capabilities must be an array.');
  const supported = new Set(['render', 'pointer', 'keyboard.activate']);
  for (const capability of required) {
    if (!supported.has(capability)) return failure('unsupported-capability', 'capability', String(capability));
  }
  let active = candidate.document;
  let disposed = false;
  let busy = false;
  let focusedId = null;
  const state = new Map();
  const check = () => {
    if (disposed) throw new Error('Canvas instance is disposed.');
    if (busy) throw new Error('Canvas instance does not support reentrant calls.');
  };
  const widthFor = node => {
    const raw = node.bind?.width != null ? state.get(node.bind.width) : undefined;
    const value = typeof raw === 'string' ? raw.trim() : '';
    const decimal = /^[+-]?(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?$/;
    const number = decimal.test(value) ? Number(value) : NaN;
    const factor = Number.isFinite(number) ? Math.max(0, Math.min(1, number)) : 1;
    return node.layout.width * factor;
  };
  const visible = node => node.bind?.visible == null || String(state.get(node.bind.visible)).toLowerCase() !== 'false';
  const frame = () => {
    const nodes = [];
    const visit = (node, parentX, parentY, clip, parentVisible) => {
      const x = parentX + node.layout.x, y = parentY + node.layout.y;
      const width = widthFor(node), height = node.layout.height;
      const ownVisible = parentVisible && visible(node);
      const clipped = node.style?.clip
        ? { left: Math.max(clip.left, x), top: Math.max(clip.top, y), right: Math.min(clip.right, x + width), bottom: Math.min(clip.bottom, y + height) }
        : clip;
      nodes.push({ node, x, y, width, height, clip: clipped, visible: ownVisible });
      for (const child of node.children || []) visit(child, x, y, clipped, ownVisible);
    };
    visit(active.root, 0, 0, { left: 0, top: 0, right: active.viewport.width, bottom: active.viewport.height }, true);
    return nodes;
  };
  const instance = {
    get document() { check(); return structuredClone(active); },
    setState(key, value) { check(); state.set(key, value); },
    getState(key) { check(); return state.get(key); },
    render() {
      check();
      busy = true;
      function draw(node, parentX, parentY) {
        if (!visible(node)) return;
        const { x: localX, y: localY, height } = node.layout;
        const x = parentX + localX, y = parentY + localY;
        const actualWidth = widthFor(node);
        context.save();
        try {
          if (node.style?.clip) { context.beginPath(); context.rect(x, y, actualWidth, height); context.clip(); }
          if (node.style?.background) { context.fillStyle = node.style.background; context.fillRect(x, y, actualWidth, height); }
          for (const child of node.children || []) draw(child, x, y);
        } finally { context.restore(); }
      }
      try {
        context.save();
        try {
          context.beginPath();
          context.rect(0, 0, active.viewport.width, active.viewport.height);
          context.clip();
          context.clearRect(0, 0, active.viewport.width, active.viewport.height);
          draw(active.root, 0, 0);
        } finally { context.restore(); }
        return { ok: true };
      } catch (error) {
        return failure('render-failed', 'context', errorCause(error));
      } finally { busy = false; }
    },
    clickAt(x, y) {
      check();
      const nodes = frame();
      for (let i = nodes.length - 1; i >= 0; i--) {
        const item = nodes[i], event = item.node.events?.click;
        if (item.visible && item.node.kind === 'button' && event && x >= item.x && x < item.x + item.width && y >= item.y && y < item.y + item.height && x >= item.clip.left && x < item.clip.right && y >= item.clip.top && y < item.clip.bottom) {
          focusedId = item.node.id;
          return { id: focusedId, event };
        }
      }
      focusedId = null;
      return null;
    },
    keyDown(key) {
      check();
      if (key !== 'Enter' && key !== ' ') return failure('unsupported-key', 'key', String(key));
      const item = frame().find(entry => entry.visible && entry.node.id === focusedId && entry.node.kind === 'button' && entry.node.events?.click);
      return { ok: true, event: item ? { id: item.node.id, event: item.node.events.click } : null };
    },
    replace(candidate) {
      check();
      busy = true;
      try {
        const next = snapshot(candidate);
        if (!next.ok) return next;
        active = next.document;
        focusedId = null;
        return { ok: true };
      } finally { busy = false; }
    },
    dispose() { if (disposed) return; check(); disposed = true; state.clear(); },
  };
  return { ok: true, instance };
}

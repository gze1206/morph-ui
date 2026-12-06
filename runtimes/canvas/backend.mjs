import { validateUil } from '../threejs/uil-loader.js';

// Experimental internal prototype. This is not a stable public API.
const failure = (code, field, cause, nodeId = null) => ({
  ok: false,
  diagnostic: { code, severity: 'error', nodeId, field, cause },
});

function validate(document) {
  if (document === null || typeof document !== 'object' || Array.isArray(document)) {
    return failure('invalid-document', 'document', 'Document must be an object.');
  }
  if (document.version !== 1) return failure('unsupported-version', 'version', String(document.version));
  try {
    validateUil(document);
    function unsupported(node) {
      const field = node.kind === 'icon' ? 'icon'
        : node.style?.image != null ? 'style.image'
        : node.style?.imageSlice != null ? 'style.imageSlice'
        : node.style?.imageTint != null ? 'style.imageTint'
        : node.bind?.image != null ? 'bind.image'
        : node.bind?.text != null ? 'bind.text'
        : node.text ? 'text'
        : node.events && Object.keys(node.events).length ? 'events'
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
    return failure('invalid-document', 'document', String(error.message));
  }
}

export function createCanvasBackend(document, { context, required = [] } = {}) {
  const invalid = validate(document);
  if (invalid) return invalid;
  if (!context || typeof context !== 'object') return failure('invalid-host', 'context', 'A Canvas context is required.');
  if (!Array.isArray(required)) return failure('invalid-capabilities', 'capability', 'Required capabilities must be an array.');
  const unsupported = required.find(capability => capability !== 'render');
  if (unsupported !== undefined) return failure('unsupported-capability', 'capability', String(unsupported));
  let active = structuredClone(document);
  let disposed = false;
  let rendering = false;
  const state = new Map();
  const check = () => {
    if (disposed) throw new Error('Canvas instance is disposed.');
    if (rendering) throw new Error('Canvas instance does not support reentrant calls.');
  };
  const instance = {
    get document() { check(); return structuredClone(active); },
    setState(key, value) { check(); state.set(key, value); },
    getState(key) { check(); return state.get(key); },
    render() {
      check();
      rendering = true;
      function draw(node, parentX, parentY) {
        if (node.bind?.visible && String(state.get(node.bind.visible)).toLowerCase() === 'false') return;
        const { x: localX, y: localY, width, height } = node.layout;
        const x = parentX + localX, y = parentY + localY;
        const rawWidth = node.bind?.width ? state.get(node.bind.width) : undefined;
        const factor = rawWidth === undefined || rawWidth === '' || !Number.isFinite(Number(rawWidth)) ? 1 : Math.max(0, Math.min(1, Number(rawWidth)));
        const actualWidth = width * factor;
        context.save();
        try {
          if (node.style?.clip) { context.beginPath(); context.rect(x, y, actualWidth, height); context.clip(); }
          if (node.style?.background) { context.fillStyle = node.style.background; context.fillRect(x, y, actualWidth, height); }
          for (const child of node.children || []) draw(child, x, y);
        } finally { context.restore(); }
      }
      try {
        context.clearRect(0, 0, active.viewport.width, active.viewport.height);
        draw(active.root, 0, 0);
        return { ok: true };
      } catch (error) {
        return failure('render-failed', 'context', String(error.message));
      } finally { rendering = false; }
    },
    replace(candidate) {
      check();
      const problem = validate(candidate);
      if (problem) return problem;
      active = structuredClone(candidate);
      return { ok: true };
    },
    dispose() { disposed = true; state.clear(); },
  };
  return { ok: true, instance };
}

import { validateUil } from '../threejs/uil-loader.js';

// Experimental internal prototype. This is not a stable public API.
const failure = (code, field, cause) => ({
  ok: false,
  diagnostic: { code, severity: 'error', nodeId: null, field, cause },
});

function validate(document) {
  if (document === null || typeof document !== 'object' || Array.isArray(document)) {
    return failure('invalid-document', 'document', 'Document must be an object.');
  }
  if (document.version !== 1) return failure('unsupported-version', 'version', String(document.version));
  try {
    validateUil(document);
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
  if (required.length) return failure('unsupported-capability', 'capability', String(required[0]));
  let active = structuredClone(document);
  let disposed = false;
  const state = new Map();
  const check = () => { if (disposed) throw new Error('Canvas instance is disposed.'); };
  const instance = {
    get document() { check(); return structuredClone(active); },
    setState(key, value) { check(); state.set(key, value); },
    getState(key) { check(); return state.get(key); },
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

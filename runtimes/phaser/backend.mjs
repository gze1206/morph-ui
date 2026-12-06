import { createCanvasBackend } from '../canvas/backend.mjs';

// Experimental entry point; the host owns the Phaser scene.
export function createPhaserBackend(document, { scene, required = [] } = {}) {
  const context = {};
  const result = createCanvasBackend(document, { context, required });
  if (!result.ok) return result;
  const core = result.instance;
  let graphics;
  try {
    if (!scene || typeof scene.add?.graphics !== 'function') throw new Error('A Phaser scene is required.');
    graphics = scene.add.graphics();
    if (!graphics || typeof graphics.destroy !== 'function') throw new Error('The scene must create disposable graphics.');
  } catch (error) {
    core.dispose();
    return { ok: false, diagnostic: { code: 'invalid-host', severity: 'error', nodeId: null, field: 'scene', cause: String(error?.message ?? error) } };
  }
  let disposed = false;
  const instance = {
    get document() { return core.document; },
    setState(key, value) { return core.setState(key, value); },
    getState(key) { return core.getState(key); },
    replace(candidate) { return core.replace(candidate); },
    render() { return core.render(); },
    clickAt(x, y) { return core.clickAt(x, y); },
    keyDown(key) { return core.keyDown(key); },
    dispose() {
      if (disposed) return;
      core.dispose();
      disposed = true;
      graphics.destroy();
    },
  };
  return { ok: true, instance };
}

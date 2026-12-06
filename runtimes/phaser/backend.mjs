import { createCanvasBackend } from '../canvas/backend.mjs';

// Experimental entry point; the host owns the Phaser scene.
export function createPhaserBackend(document, { scene, required = [] } = {}) {
  let graphics;
  let clip = null;
  let path = null;
  const stack = [];
  const context = {
    fillStyle: '#000000',
    save() { stack.push({ clip, fillStyle: this.fillStyle }); },
    restore() { const saved = stack.pop(); clip = saved.clip; this.fillStyle = saved.fillStyle; },
    beginPath() { path = null; },
    rect(x, y, width, height) { path = { left: x, top: y, right: x + width, bottom: y + height }; },
    clip() {
      clip = clip === null ? path : {
        left: Math.max(clip.left, path.left), top: Math.max(clip.top, path.top),
        right: Math.min(clip.right, path.right), bottom: Math.min(clip.bottom, path.bottom),
      };
    },
    clearRect() { graphics.clear(); },
    fillRect(x, y, width, height) {
      const left = Math.max(x, clip.left), top = Math.max(y, clip.top);
      const right = Math.min(x + width, clip.right), bottom = Math.min(y + height, clip.bottom);
      if (right <= left || bottom <= top) return;
      const color = Number.parseInt(this.fillStyle.slice(1, 7), 16);
      const alpha = this.fillStyle.length === 9 ? Number.parseInt(this.fillStyle.slice(7, 9), 16) / 255 : 1;
      graphics.fillStyle(color, alpha);
      graphics.fillRect(left, top, right - left, bottom - top);
    },
  };
  const result = createCanvasBackend(document, { context, required });
  if (!result.ok) return result;
  const core = result.instance;
  try {
    if (!scene || typeof scene.add?.graphics !== 'function') throw new Error('A Phaser scene is required.');
    graphics = scene.add.graphics();
    if (!graphics || ['destroy', 'clear', 'fillStyle', 'fillRect'].some(name => typeof graphics[name] !== 'function')) {
      throw new Error('The scene must create disposable graphics with drawing methods.');
    }
  } catch (error) {
    core.dispose();
    let cause = String(error?.message ?? error);
    try { if (typeof graphics?.destroy === 'function') graphics.destroy(); }
    catch (cleanup) { cause += `; cleanup failed: ${String(cleanup?.message ?? cleanup)}`; }
    return { ok: false, diagnostic: { code: 'invalid-host', severity: 'error', nodeId: null, field: 'scene', cause } };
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

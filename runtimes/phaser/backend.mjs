import { createCanvasBackend } from '../canvas/backend.mjs';
import { captureRequirements } from '../canvas/capabilities.mjs';

const errorCause = error => { try { return String(error?.message ?? error); } catch { return 'Unprintable thrown value.'; } };
const failure = (code, field, cause) => ({ ok: false, diagnostic: { code, severity: 'error', nodeId: null, field, cause } });
const reportFailure = (sink, result) => {
  if (!sink) return result;
  try { sink({ ...result.diagnostic }); }
  catch (error) { return { ...result, diagnostic: { ...result.diagnostic, cause: `${result.diagnostic.cause}; diagnostic sink failed: ${errorCause(error)}` } }; }
  return result;
};

// Wrap every ticket operation in the Phaser gate, including immediate callbacks on cancelled tickets.
function wrapResourceSlot(slot, call) {
  const tickets = new WeakMap();
  const wrap = inner => {
    const outer = Object.freeze({
      id: inner.id, signal: inner.signal,
      onCancel(callback) {
        const unsubscribe = call(() => inner.onCancel(callback), true);
        return () => call(() => unsubscribe(), true);
      },
    });
    tickets.set(outer, inner);
    return outer;
  };
  const unwrap = ticket => {
    if ((typeof ticket !== 'object' && typeof ticket !== 'function') || ticket === null || !tickets.has(ticket)) throw new TypeError('Ticket belongs to another slot or is invalid.');
    return tickets.get(ticket);
  };
  const outcome = result => result?.kind === 'retry' ? Object.freeze({ ...result, ticket: wrap(result.ticket) }) : result;
  return Object.freeze({
    get current() { return call(() => slot.current); },
    get currentId() { return call(() => slot.currentId); },
    get currentRequestId() { return call(() => slot.currentRequestId); },
    begin(resourceId, options) { return call(() => wrap(slot.begin(resourceId, options))); },
    complete(ticket, result) { return call(() => outcome(slot.complete(unwrap(ticket), result)), true); },
    completeSuccess(ticket, lease) { return call(() => outcome(slot.completeSuccess(unwrap(ticket), lease)), true); },
    completeFailure(ticket, cause) { return call(() => outcome(slot.completeFailure(unwrap(ticket), cause)), true); },
    completeCancelled(ticket) { return call(() => outcome(slot.completeCancelled(unwrap(ticket))), true); },
    cancel() { return call(() => slot.cancel()); },
  });
}

function createSurfaceBackend(document, { scene, required, text, images, surface, textureKey, diagnosticSink }) {
  let context, width, height;
  try {
    if (!surface || typeof surface.getContext !== 'function') throw new Error('A Canvas surface is required.');
    width = surface.width; height = surface.height;
    if (!Number.isInteger(width) || width <= 0 || !Number.isInteger(height) || height <= 0) throw new Error('Surface dimensions must be positive integers.');
    context = surface.getContext('2d');
    if (!context) throw new Error('A Canvas 2D context is required.');
    if (typeof textureKey !== 'string' || !textureKey) throw new Error('A texture key is required.');
  } catch (error) { return failure('invalid-host', 'surface', errorCause(error)); }
  const created = createCanvasBackend(document, { context, required, text, images, diagnosticSink });
  if (!created.ok) return created;
  const core = created.instance;
  const initialViewport = core.document.viewport;
  if (initialViewport.width > width || initialViewport.height > height) {
    core.dispose();
    return failure('invalid-surface', 'surface', 'The surface is smaller than the viewport.');
  }
  let texture, image, ownsTexture = false;
  try {
    if (!scene || typeof scene.textures?.exists !== 'function' || typeof scene.textures?.addCanvas !== 'function' || typeof scene.textures?.remove !== 'function' || typeof scene.make?.image !== 'function' || typeof scene.add?.existing !== 'function') throw new Error('A Phaser scene with texture and image services is required.');
    if (scene.textures.exists(textureKey)) throw new Error('Texture key is already in use.');
    ownsTexture = true;
    texture = scene.textures.addCanvas(textureKey, surface);
    if (!texture || typeof texture.refresh !== 'function') throw new Error('A refreshable Canvas texture is required.');
    image = scene.make.image({ key: textureKey, add: false });
    if (!image || ['destroy', 'setOrigin', 'setCrop', 'setVisible'].some(name => typeof image[name] !== 'function')) throw new Error('A disposable Phaser image is required.');
    image.setOrigin(0, 0);
    image.setVisible(false);
    scene.add.existing(image);
  } catch (error) {
    core.dispose();
    const errors = [errorCause(error)];
    try { if (typeof image?.destroy === 'function') image.destroy(); } catch (cleanup) { errors.push(errorCause(cleanup)); }
    try { if (ownsTexture) scene.textures.remove(textureKey); } catch (cleanup) { errors.push(errorCause(cleanup)); }
    return failure('invalid-host', 'scene', errors.join('; '));
  }
  let disposed = false, busy = false;
  const resourceFacades = new Map();
  const call = (action, allowDisposed = false) => {
    if (busy) throw new Error('Phaser instance does not support reentrant calls.');
    if (disposed && !allowDisposed) throw new Error('Phaser instance is disposed.');
    busy = true;
    try { return action(); } finally { busy = false; }
  };
  return { ok: true, instance: {
    get document() { return call(() => core.document); },
    get display() { return call(() => image); },
    setState(key, value) { return call(() => core.setState(key, value)); },
    getState(key) { return call(() => core.getState(key)); },
    createTextSession(host, policy, fallbackFontId) {
      return call(() => {
        const session = core.createTextSession(host, policy, fallbackFontId);
        return Object.freeze({
          tryPrepare(text) { return call(() => session.tryPrepare(text)); },
          tryDraw(token) { return call(() => session.tryDraw(token)); },
        });
      });
    },
    resourcesFor(id) {
      return call(() => {
        const slot = core.resourcesFor(id);
        if (resourceFacades.has(id)) return resourceFacades.get(id);
        const facade = wrapResourceSlot(slot, call);
        resourceFacades.set(id, facade);
        return facade;
      });
    },
    replace(candidate) {
      return call(() => {
        let copy;
        try { copy = structuredClone(candidate); }
        catch (error) { return reportFailure(diagnosticSink, failure('invalid-document', 'document', errorCause(error))); }
        try {
          const viewport = copy?.viewport;
          if (surface.width !== width || surface.height !== height || (viewport && (viewport.width > width || viewport.height > height))) return reportFailure(diagnosticSink, failure('invalid-surface', 'surface', 'Surface dimensions changed or are smaller than the viewport.'));
        } catch (error) { return reportFailure(diagnosticSink, failure('invalid-surface', 'surface', errorCause(error))); }
        return core.replace(copy);
      });
    },
    clickAt(x, y) { return call(() => core.clickAt(x, y)); },
    keyDown(key) { return call(() => core.keyDown(key)); },
    render() {
      return call(() => {
        try {
          image.setVisible(false);
          const viewport = core.document.viewport;
          if (surface.width !== width || surface.height !== height || viewport.width > width || viewport.height > height) return reportFailure(diagnosticSink, failure('invalid-surface', 'surface', 'Surface dimensions changed or are smaller than the viewport.'));
          const result = core.render();
          if (!result.ok) return result;
          image.setCrop(0, 0, viewport.width, viewport.height);
          texture.refresh();
          image.setVisible(true);
          return { ok: true };
        } catch (error) { return reportFailure(diagnosticSink, failure('render-failed', 'scene', errorCause(error))); }
      });
    },
    dispose() {
      if (disposed && !busy) return;
      return call(() => {
        disposed = true;
        const errors = [], causes = [];
        let callbackFailed = false;
        try { const result = core.dispose(); if (result?.ok === false) errors.push(result.diagnostic.cause); } catch (error) { callbackFailed = true; errors.push(errorCause(error)); causes.push(error); }
        diagnosticSink = null;
        try { image.destroy(); } catch (error) { errors.push(errorCause(error)); causes.push(error); }
        try { scene.textures.remove(textureKey); } catch (error) { errors.push(errorCause(error)); causes.push(error); }
        if (callbackFailed) { if (causes.length === 1) throw causes[0]; throw new AggregateError(causes, 'Phaser cleanup failed.'); }
        return errors.length ? failure('resource-release-failed', 'resource', errors.join('; ')) : undefined;
      });
    },
  } };
}

// Experimental entry point; the host owns the Phaser scene.
export function createPhaserBackend(document, options = {}) {
  let sink, required, requirementError, delivered = false;
  try { required = captureRequirements(options?.required); }
  catch (error) { requirementError = failure('invalid-host', 'required', errorCause(error)); }
  try { sink = options?.diagnosticSink; }
  catch (error) { return requirementError ?? failure('invalid-host', 'diagnosticSink', errorCause(error)); }
  if (sink != null && typeof sink !== 'function') return failure('invalid-host', 'diagnosticSink', 'Diagnostic sink must be a function.');
  const relay = sink && (diagnostic => { delivered = true; sink(diagnostic); });
  const result = requirementError || createPhaserBackendCore(document, options, relay, required);
  if (!result.ok && sink && !delivered) return reportFailure(sink, result);
  return result;
}

function createPhaserBackendCore(document, options, diagnosticSink, required) {
  if (options == null) return failure('invalid-host', 'options', 'Options are required.');
  let scene, text, images, surface, textureKey, field = 'scene';
  try {
    scene = options.scene;
    field = 'text'; text = options.text;
    field = 'images'; images = options.images; if (images === undefined) images = false;
    field = 'surface'; surface = options.surface;
    field = 'textureKey'; textureKey = options.textureKey;
  } catch (error) { return failure('invalid-host', field, errorCause(error)); }
  if (typeof images !== 'boolean') return failure('invalid-host', 'images', 'Images option must be a boolean.');
  if (surface !== undefined) return createSurfaceBackend(document, { scene, required, text, images, surface, textureKey, diagnosticSink });
  if (text !== undefined) return failure('invalid-host', 'surface', 'Text requires an explicit Canvas surface.');
  if (images !== false) return failure('invalid-host', 'surface', 'Images require an explicit Canvas surface.');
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
  const result = createCanvasBackend(document, { context, required, diagnosticSink });
  if (!result.ok) return result;
  const core = result.instance;
  let missingRender = false;
  try {
    if (!scene || typeof scene.add?.graphics !== 'function') throw new Error('A Phaser scene is required.');
    graphics = scene.add.graphics();
    missingRender = !graphics || ['clear', 'fillStyle', 'fillRect'].some(name => typeof graphics[name] !== 'function');
    if (missingRender) throw new Error('The scene must create graphics with drawing methods.');
    if (typeof graphics.destroy !== 'function') throw new Error('The scene must create disposable graphics.');
  } catch (error) {
    core.dispose();
    let cause = errorCause(error);
    try { if (typeof graphics?.destroy === 'function') graphics.destroy(); }
    catch (cleanup) { cause += `; cleanup failed: ${errorCause(cleanup)}`; missingRender = false; }
    if (missingRender) return failure('unsupported-capability', 'capability', 'morph.render');
    return { ok: false, diagnostic: { code: 'invalid-host', severity: 'error', nodeId: null, field: 'scene', cause } };
  }
  let disposed = false, busy = false;
  const call = (action, allowDisposed = false) => {
    if (busy) throw new Error('Phaser instance does not support reentrant calls.');
    if (disposed && !allowDisposed) throw new Error('Phaser instance is disposed.');
    busy = true;
    try { return action(); } finally { busy = false; }
  };
  const resourceFacades = new Map();
  const instance = {
    get document() { return call(() => core.document); },
    setState(key, value) { return call(() => core.setState(key, value)); },
    getState(key) { return call(() => core.getState(key)); },
    resourcesFor(id) {
      return call(() => {
        const slot = core.resourcesFor(id);
        if (!resourceFacades.has(id)) resourceFacades.set(id, wrapResourceSlot(slot, call));
        return resourceFacades.get(id);
      });
    },
    replace(candidate) { return call(() => core.replace(candidate)); },
    render() { return call(() => core.render()); },
    clickAt(x, y) { return call(() => core.clickAt(x, y)); },
    keyDown(key) { return call(() => core.keyDown(key)); },
    dispose() {
      if (disposed && !busy) return;
      return call(() => {
        disposed = true;
        const errors = [], causes = [];
        let callbackFailed = false;
        try { const result = core.dispose(); if (result?.ok === false) errors.push(result.diagnostic.cause); } catch (error) { callbackFailed = true; errors.push(errorCause(error)); causes.push(error); }
        try { graphics.destroy(); } catch (error) { errors.push(errorCause(error)); causes.push(error); }
        if (callbackFailed) { if (causes.length === 1) throw causes[0]; throw new AggregateError(causes, 'Phaser cleanup failed.'); }
        return errors.length ? failure('resource-release-failed', 'resource', errors.join('; ')) : undefined;
      });
    },
  };
  return { ok: true, instance };
}

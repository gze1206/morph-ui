import { validateUil } from '../threejs/uil-loader.js';
import { createResourceSlot } from './resources.mjs';
import { captureRequirements, isValidCapabilityName } from './capabilities.mjs';

const textFrameHooks = Symbol.for('morph.canvas.text.frame');

// Experimental internal prototype. This is not a stable public API.
const failure = (code, field, cause, nodeId = null) => ({
  ok: false,
  diagnostic: { code, severity: 'error', nodeId, field, cause },
});
const errorCause = error => { try { return String(error?.message ?? error); } catch { return 'Unprintable thrown value.'; } };

function validate(document, textEnabled, imagesEnabled) {
  if (document === null || typeof document !== 'object' || Array.isArray(document)) {
    return failure('invalid-document', 'document', 'Document must be an object.');
  }
  if (document.version !== 1) return failure('unsupported-version', 'version', String(document.version));
  try {
    validateUil(document);
    function unsupported(node) {
      if (!Array.isArray(node.children)) return failure('invalid-document', 'children', 'Children must be an array.', node.id);
      const field = node.kind === 'icon' && !textEnabled && !node.style?.image ? 'icon'
        : !imagesEnabled && node.style?.image != null ? 'style.image'
        : !imagesEnabled && node.style?.imageSlice != null ? 'style.imageSlice'
        : !imagesEnabled && node.style?.imageTint != null ? 'style.imageTint'
        : !imagesEnabled && node.bind?.image != null ? 'bind.image'
        : !textEnabled && ['label', 'button', 'icon'].includes(node.kind) && node.bind?.text != null ? 'bind.text'
        : !textEnabled && ['label', 'button', 'icon'].includes(node.kind) && node.text ? 'text'
        : node.events && (node.kind !== 'button' || Object.keys(node.events).some(key => key !== 'click')) ? 'events'
        : null;
      if (field) return failure('unsupported-feature', field, 'Canvas prototype does not support this field.', node.id);
      if (node.style?.imageSlice && node.style.imageSlice.some(value => !Number.isInteger(value) || value > 2147483647)) {
        return failure('invalid-document', 'style.imageSlice', 'Image slice must contain nonnegative integers.', node.id);
      }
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

function snapshot(document, textEnabled, imagesEnabled) {
  let copy;
  try { copy = structuredClone(document); }
  catch (error) { return failure('invalid-document', 'document', errorCause(error)); }
  const problem = validate(copy, textEnabled, imagesEnabled);
  return problem || { ok: true, document: copy };
}

function reportFailure(sink, result) {
  if (!sink || result?.ok !== false) return result;
  try { sink({ ...result.diagnostic }); }
  catch (error) { return { ...result, diagnostic: { ...result.diagnostic, cause: `${result.diagnostic.cause}; diagnostic sink failed: ${errorCause(error)}` } }; }
  return result;
}

export function createCanvasBackend(document, options = {}) {
  let sink, required, requirementError;
  try { required = captureRequirements(options?.required); }
  catch (error) { requirementError = failure('invalid-host', 'required', errorCause(error)); }
  try { sink = options?.diagnosticSink; }
  catch (error) { return requirementError ?? failure('invalid-host', 'diagnosticSink', errorCause(error)); }
  if (sink != null && typeof sink !== 'function') return failure('invalid-host', 'diagnosticSink', 'Diagnostic sink must be a function.');
  if (requirementError) return reportFailure(sink, requirementError);
  const result = createCanvasBackendCore(document, options, sink, required);
  return reportFailure(sink, result);
}

function createCanvasBackendCore(document, options, sink, required) {
  if (options == null) return failure('invalid-host', 'options', 'Options are required.');
  let context, text, images, field = 'context';
  try {
    context = options.context;
    field = 'text'; text = options.text;
    field = 'images'; images = options.images; if (images === undefined) images = false;
  } catch (error) { return failure('invalid-host', field, errorCause(error)); }
  if (typeof images !== 'boolean') return failure('invalid-host', 'images', 'Images option must be a boolean.');
  let textOptions = null;
  try {
    if (text !== undefined) {
      if (!text) return failure('invalid-host', 'text', 'A text host, font ID and positive finite scale are required.');
      const { host, fontId, fallbackFontId, scale } = text;
      if (typeof fontId !== 'string' || !fontId || !host || ['status', 'measure', 'draw'].some(name => typeof host[name] !== 'function') || (fallbackFontId !== undefined && (typeof fallbackFontId !== 'string' || !fallbackFontId)) || (scale !== undefined && (!Number.isFinite(scale) || scale <= 0))) {
        return failure('invalid-host', 'text', 'A text host, font ID and positive finite scale are required.');
      }
      textOptions = { host, fontId, fallbackFontId, scale: scale ?? 1 };
    }
  } catch (error) { return failure('invalid-host', 'text', errorCause(error)); }
  const candidate = snapshot(document, textOptions !== null, images);
  if (!candidate.ok) return candidate;
  if (!context || typeof context !== 'object') return failure('invalid-host', 'context', 'A Canvas context is required.');
  try {
    if (required === null) return failure('invalid-capabilities', 'capability', 'Required capabilities are null.');
    if (!Array.isArray(required)) return failure('invalid-capabilities', 'capability', 'Required capabilities must be an array.');
    const supported = new Set(['morph.render', 'morph.pointer', 'morph.keyboard.activate', 'morph.resource']);
    if (textOptions) supported.add('morph.text');
    for (const capability of required) {
      const name = capability?.name;
      if (!isValidCapabilityName(name)) return failure('invalid-capability-name', 'capability', 'Invalid capability name.');
      const version = capability?.version;
      if (typeof version !== 'number' || !Number.isInteger(version) || version < -2147483648 || version > 2147483647) return failure('invalid-capability-version', 'capability', 'Invalid capability version.');
      if (version <= 0) return failure('invalid-capability-version', 'capability', `${name}@${version}`);
      if (!supported.has(name)) return failure('unsupported-capability', 'capability', name);
      if (version !== 1) return failure('unsupported-capability-version', 'capability', `${name}@${version}`);
    }
  } catch (error) { return failure('invalid-capabilities', 'capability', errorCause(error)); }
  try {
    if (['save', 'restore', 'clearRect', 'beginPath', 'rect', 'clip', 'fillRect'].some(name => typeof context[name] !== 'function')) {
      return failure('unsupported-capability', 'capability', 'morph.render');
    }
    if (images && typeof context.drawImage !== 'function') return failure('invalid-host', 'context', 'Image drawing requires drawImage.');
  } catch (error) { return failure('invalid-host', 'context', errorCause(error)); }
  let active = candidate.document;
  let disposed = false;
  let busy = false;
  let focusedId = null;
  let textGeneration = 0;
  const state = new Map();
  const textFrameOwner = {};
  const resourceSlots = new Map();
  const check = () => {
    if (busy) throw new Error('Canvas instance does not support reentrant calls.');
    if (disposed) throw new Error('Canvas instance is disposed.');
  };
  const resourceCall = (allowDisposed, action, reportResult = false) => {
    if (busy) throw new Error('Canvas instance does not support reentrant calls.');
    if (disposed && !allowDisposed) throw new Error('Canvas instance is disposed.');
    busy = true;
    try {
      const result = action();
      if ((typeof reportResult === 'function' ? reportResult() : reportResult) && !disposed && result?.kind === 'rejected' && result.diagnostic.code !== 'diagnostic-sink-failed') {
        const reported = reportFailure(sink, { ok: false, diagnostic: result.diagnostic });
        return { ...result, diagnostic: reported.diagnostic };
      }
      return result;
    } finally { busy = false; }
  };
  const clearResources = disposeSlots => {
    const errors = [], causes = [];
    let callbackFailed = false;
    for (const { slot } of resourceSlots.values()) {
      try {
        const result = disposeSlots ? slot.dispose() : slot.reset();
        if (result?.kind === 'rejected') { errors.push(result.diagnostic.cause); causes.push(...(result.cleanupCauses ?? [new Error(result.diagnostic.cause)])); }
      } catch (error) { callbackFailed = true; errors.push(errorCause(error)); causes.push(error); }
    }
    if (callbackFailed) {
      if (causes.length === 1) throw causes[0];
      throw new AggregateError(causes, 'Resource cleanup failed.');
    }
    return errors.length ? failure('resource-release-failed', 'resource', errors.join('; ')) : null;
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
  class RenderFailure {
    constructor(diagnostic) { this.diagnostic = diagnostic; }
  }
  const textError = (code, node, cause, severity = 'error') => {
    const result = failure(code, code.startsWith('font-') || code.startsWith('diagnostic-') ? 'font' : 'text', cause, node.id);
    result.diagnostic.severity = severity;
    throw new RenderFailure(result);
  };
  let fontFailureCause;
  const readiness = (node, fontId, text, policy) => {
    let status, reason;
    try {
      const response = textOptions.host.status(fontId, text, policy);
      status = response && typeof response === 'object' ? response.status : response;
      reason = status === 'failed' && response && typeof response === 'object' ? response.cause : undefined;
      if (status === 'failed') fontFailureCause = reason === undefined ? fontId : String(reason);
    } catch (error) { textError('font-status-failed', node, errorCause(error)); }
    if (status === 'ready') return true;
    if (status === 'pending') textError('font-pending', node, fontId, 'warning');
    if (status === 'failed') return false;
    textError('font-status-failed', node, 'Unknown font status.');
  };
  const imageFor = node => {
    const bound = node.bind?.image == null ? undefined : state.get(node.bind.image);
    return typeof bound === 'string' && bound.length ? bound : node.style?.image;
  };
  const textFor = node => node.bind?.text == null ? (node.text ?? (node.kind === 'icon' && !imageFor(node) ? node.icon : null)) : node.bind.text.replace(/\{([^{}]+)\}/g, (_, key) => String(state.get(key) ?? ''));
  const sliceAxis = (size, source, start, end) => {
    const sourceScale = start + end > source ? source / (start + end) : 1;
    start *= sourceScale; end *= sourceScale;
    const targetScale = start + end > size ? size / (start + end) : 1;
    return { source: [0, start, source - end, source], target: [0, start * targetScale, size - end * targetScale, size] };
  };
  const tintImage = (source, width, height, tint) => {
    const owner = context.canvas?.ownerDocument;
    const scratch = owner ? owner.createElement('canvas') : new OffscreenCanvas(width, height);
    scratch.width = width; scratch.height = height;
    const target = scratch.getContext('2d');
    if (!target) throw new Error('A temporary Canvas 2D context is required for image tint.');
    target.drawImage(source, 0, 0, width, height);
    const pixels = target.getImageData(0, 0, width, height);
    const factors = [1, 3, 5, 7].map(offset => offset < tint.length ? parseInt(tint.slice(offset, offset + 2), 16) / 255 : 1);
    for (let i = 0; i < pixels.data.length; i += 4) {
      for (let channel = 0; channel < 4; channel++) pixels.data[i + channel] *= factors[channel];
    }
    target.putImageData(pixels, 0, 0);
    return scratch;
  };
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
    createTextSession(host, policy, fallbackFontId = null) {
      check();
      if (!textOptions) throw new Error('Text capability is unavailable.');
      busy = true;
      try {
        if (!host || ['status', 'measure', 'draw'].some(name => typeof host[name] !== 'function')) throw new TypeError('A text host is required.');
        if (!policy) throw new TypeError('Invalid text policy.');
        const { fontId, scale, wrapWidth } = policy;
        if (typeof fontId !== 'string' || !fontId || !Number.isFinite(scale) || scale <= 0 || !Number.isFinite(wrapWidth) || wrapWidth < 0 || (fallbackFontId !== null && (typeof fallbackFontId !== 'string' || !fallbackFontId))) throw new TypeError('Invalid text policy.');
        const original = Object.freeze({ fontId, scale, wrapWidth });
        const generation = textGeneration, tokens = new WeakMap();
        const invoke = action => {
          check();
          if (generation !== textGeneration) throw new Error('Text session belongs to a previous document generation.');
          busy = true;
          try { return action(); } finally { busy = false; }
        };
        const status = (id, text, policy) => {
          try {
            const response = host.status(id, text, policy);
            const value = response && typeof response === 'object' ? response.status : response;
            if (value === 'ready') return { ok: true };
            if (value === 'pending') { const result = failure('font-pending', 'font', id); result.diagnostic.severity = 'warning'; return result; }
            if (value === 'failed') { const cause = response?.cause; return failure('font-failed', 'font', cause == null || cause === '' ? 'Unknown font failure.' : String(cause)); }
            return failure('font-status-failed', 'font', 'Unknown font status.');
          } catch (error) { return failure('font-status-failed', 'font', errorCause(error)); }
        };
        return Object.freeze({
          tryPrepare(text) { return invoke(() => {
            if (typeof text !== 'string') throw new TypeError('Text must be a string.');
            let selected = original;
            const first = status(original.fontId, text, original);
            if (!first.ok) {
              if (first.diagnostic.code !== 'font-failed' || fallbackFontId === null) return first;
              const next = status(fallbackFontId, text, { ...original, fontId: fallbackFontId });
              if (!next.ok) return next;
              const cause = `Font failure: ${first.diagnostic.cause}; fallback: ${fallbackFontId}`;
              if (!sink) return failure('diagnostic-required', 'font', `${cause}; diagnostic sink required.`);
              try {
                sink({ code:'font-unavailable', severity:'warning', nodeId:null, field:'font', cause:first.diagnostic.cause });
                sink({ code:'font-fallback', severity:'warning', nodeId:null, field:'font', cause:fallbackFontId });
              } catch (error) { return failure('diagnostic-sink-failed', 'font', `${cause}; diagnostic sink failed: ${errorCause(error)}`); }
              selected = Object.freeze({ ...original, fontId: fallbackFontId });
            }
            let size;
            try { const measured = host.measure(selected, text); size = { width: measured?.width, height: measured?.height }; }
            catch (error) { return failure('text-measure-failed', 'text', errorCause(error)); }
            if (!Number.isFinite(size.width) || size.width < 0 || !Number.isFinite(size.height) || size.height < 0) return failure('invalid-text-metrics', 'text', 'Measured dimensions must be finite and nonnegative.');
            const token = Object.freeze({});
            tokens.set(token, { policy: selected, text, size: Object.freeze(size) });
            return { ok: true, token };
          }); },
          tryDraw(token) { return invoke(() => {
            if ((typeof token !== 'object' && typeof token !== 'function') || token === null || !tokens.has(token)) throw new TypeError('Invalid text token.');
            const prepared = tokens.get(token), ready = status(prepared.policy.fontId, prepared.text, prepared.policy);
            if (!ready.ok) return ready;
            try { host.draw(prepared.policy, prepared.text, prepared.size); return { ok:true }; }
            catch (error) { return failure('text-draw-failed', 'text', errorCause(error)); }
          }); },
        });
      } finally { busy = false; }
    },
    resourcesFor(id) {
      check();
      if (typeof id !== 'string' || !id) throw new TypeError('A resource slot ID is required.');
      if (!resourceSlots.has(id)) {
        let currentCompletion = false;
        const slot = createResourceSlot(sink, id, current => { currentCompletion = current; }, action => resourceCall(true, action));
        const tickets = new WeakSet();
        const remember = result => {
          if (result?.kind === 'retry') tickets.add(result.ticket);
          if (result?.diagnostic) Object.freeze(result.diagnostic);
          return result == null ? result : Object.freeze(result);
        };
        const complete = (ticket, result, strict = false) => {
          currentCompletion = false;
          return remember(resourceCall(true, () => {
            if ((typeof ticket !== 'object' && typeof ticket !== 'function') || ticket === null || !tickets.has(ticket)) throw new TypeError('Ticket belongs to another slot or is invalid.');
            return slot.complete(ticket, result, strict);
          }, () => currentCompletion));
        };
        const facade = {
          get current() { return resourceCall(false, () => slot.currentLease); },
          get currentId() { return resourceCall(false, () => slot.currentId); },
          get currentRequestId() { return resourceCall(false, () => slot.currentRequestId); },
          begin(resourceId, options) { return resourceCall(false, () => { const normalized = typeof options === 'string' ? { fallbackId: options } : options; const ticket = slot.begin(resourceId, normalized); tickets.add(ticket); return ticket; }); },
          complete,
          completeSuccess(ticket, lease) { return complete(ticket, { kind: 'success', lease }, true); },
          completeFailure(ticket, cause) { return complete(ticket, { kind: 'failure', cause }, true); },
          completeCancelled(ticket) { return complete(ticket, { kind: 'cancelled' }, true); },
          cancel() { return remember(resourceCall(false, () => slot.cancel(), true)); },
        };
        resourceSlots.set(id, { slot, facade });
      }
      return resourceSlots.get(id).facade;
    },
    render() {
      check();
      busy = true;
      function draw(node, parentX, parentY, prepared) {
        if (!visible(node)) return;
        const { x: localX, y: localY, height } = node.layout;
        const x = parentX + localX, y = parentY + localY;
        const actualWidth = widthFor(node);
        context.save();
        try {
          if (node.style?.clip) { context.beginPath(); context.rect(x, y, actualWidth, height); context.clip(); }
          if (node.style?.background) { context.fillStyle = node.style.background; context.fillRect(x, y, actualWidth, height); }
          if (prepared.images.has(node.id)) {
            const image = prepared.images.get(node.id);
            if (!image.slice) context.drawImage(image.source, x, y, actualWidth, height);
            else {
              const horizontal = sliceAxis(actualWidth, image.width, image.slice[0], image.slice[2]);
              const vertical = sliceAxis(height, image.height, image.slice[1], image.slice[3]);
              for (let row = 0; row < 3; row++) for (let column = 0; column < 3; column++) {
                const sw = horizontal.source[column + 1] - horizontal.source[column], sh = vertical.source[row + 1] - vertical.source[row];
                const dw = horizontal.target[column + 1] - horizontal.target[column], dh = vertical.target[row + 1] - vertical.target[row];
                if (sw > 0 && sh > 0 && dw > 0 && dh > 0) context.drawImage(image.source, horizontal.source[column], vertical.source[row], sw, sh, x + horizontal.target[column], y + vertical.target[row], dw, dh);
              }
            }
          }
          const item = prepared.text.get(node.id);
          if (item) {
            if (!readiness(node, item.policy.fontId, item.text, item.policy)) textError('font-failed', node, fontFailureCause);
            const style = Object.freeze({ color: node.style?.color ?? '#ffffff', textAlign: node.style?.textAlign ?? 'left', verticalAlign: node.style?.verticalAlign ?? 'top' });
            context.save();
            try {
              context.beginPath(); context.rect(x, y, actualWidth, height); context.clip();
              try { textOptions.host.draw(item.policy, item.text, item.size, Object.freeze({ x, y, width: actualWidth, height }), context, style); }
              catch (error) { textError('text-draw-failed', node, errorCause(error)); }
            } finally { context.restore(); }
          }
          for (const child of node.children || []) draw(child, x, y, prepared);
        } finally { context.restore(); }
      }
      let finishTextFrame;
      try {
        const hooks = textOptions?.host?.[textFrameHooks];
        if (hooks) {
          const frameToken = hooks.begin(textFrameOwner);
          finishTextFrame = () => hooks.end(frameToken);
        }
        const prepared = { text: new Map(), images: new Map() };
        if (images) {
          for (const item of frame()) {
            const imageId = imageFor(item.node);
            if (!item.visible || !imageId) continue;
            const entry = resourceSlots.get(item.node.id);
            if (!entry || entry.slot.currentRequestId !== imageId || entry.slot.currentLease === null) {
              const result = failure('resource-pending', 'image', imageId, item.node.id);
              result.diagnostic.severity = 'warning';
              throw new RenderFailure(result);
            }
            const image = entry.slot.current;
            if (image === null) throw new RenderFailure(failure('resource-invalid', 'image', 'The image lease has no resource.', item.node.id));
            const slice = item.node.style?.imageSlice;
            let width, height;
            if (slice || item.node.style?.imageTint) {
              width = image.naturalWidth ?? image.videoWidth ?? image.width;
              height = image.naturalHeight ?? image.videoHeight ?? image.height;
              if (!Number.isFinite(width) || width <= 0 || !Number.isFinite(height) || height <= 0) {
                throw new RenderFailure(failure('invalid-image-size', 'image', 'Image dimensions must be finite and positive.', item.node.id));
              }
            }
            let source = image;
            if (item.node.style?.imageTint) {
              try { source = tintImage(image, width, height, item.node.style.imageTint); }
              catch (error) { throw new RenderFailure(failure('image-tint-failed', 'style.imageTint', errorCause(error), item.node.id)); }
            }
            prepared.images.set(item.node.id, { source, slice, width, height });
          }
        }
        if (textOptions) {
          context.save();
          try { for (const item of frame()) {
            if (item.node.kind !== 'label' && item.node.kind !== 'button' && item.node.kind !== 'icon') continue;
            const textValue = textFor(item.node);
            if (!item.visible || !textValue) continue;
            let fontId = textOptions.fontId;
            const fontPolicy = Object.freeze({ fontSize: item.node.style?.fontSize ?? 16, scale: textOptions.scale });
            if (!readiness(item.node, fontId, textValue, fontPolicy)) {
              const primaryCause = fontFailureCause;
              fontId = textOptions.fallbackFontId;
              if (!fontId) textError('font-failed', item.node, primaryCause);
              if (!readiness(item.node, fontId, textValue, fontPolicy)) textError('font-failed', item.node, `Font failure: ${primaryCause}; fallback: ${fontFailureCause}`);
              const cause = `Font failure: ${primaryCause}; fallback: ${fontId}`;
              if (!sink) textError('diagnostic-required', item.node, `${cause}; diagnostic sink required.`);
              try {
                sink({ code: 'font-unavailable', severity: 'warning', nodeId: item.node.id, field: 'font', cause: primaryCause });
                sink({ code: 'font-fallback', severity: 'warning', nodeId: item.node.id, field: 'font', cause: fontId });
              } catch (error) { textError('diagnostic-sink-failed', item.node, `${cause}; diagnostic sink failed: ${errorCause(error)}`); }
            }
            const policy = Object.freeze({ fontId, scale: textOptions.scale, wrapWidth: item.width, fontSize: item.node.style?.fontSize ?? 16 });
            let width, height;
            try {
              const metrics = textOptions.host.measure(policy, textValue);
              width = metrics?.width; height = metrics?.height;
            }
            catch (error) { textError('text-measure-failed', item.node, errorCause(error)); }
            if (!Number.isFinite(width) || width < 0 || !Number.isFinite(height) || height < 0) textError('invalid-text-metrics', item.node, 'Measured dimensions must be finite and nonnegative.');
            prepared.text.set(item.node.id, { policy, text: textValue, size: Object.freeze({ width, height }) });
          } } finally { context.restore(); }
        }
        context.save();
        try {
          context.beginPath();
          context.rect(0, 0, active.viewport.width, active.viewport.height);
          context.clip();
          context.clearRect(0, 0, active.viewport.width, active.viewport.height);
          draw(active.root, 0, 0, prepared);
        } finally { context.restore(); }
        return { ok: true };
      } catch (error) {
        try { if (error instanceof RenderFailure) return error.diagnostic.diagnostic.code === 'diagnostic-sink-failed' ? error.diagnostic : reportFailure(sink, error.diagnostic); } catch { /* Thrown proxies can reject prototype access. */ }
        return reportFailure(sink, failure('render-failed', 'context', errorCause(error)));
      } finally {
        try { if (finishTextFrame) finishTextFrame(); }
        catch (error) { return reportFailure(sink, failure('text-frame-failed', 'text', errorCause(error))); }
        finally { busy = false; }
      }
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
      if (key !== 'Enter' && key !== ' ') {
        busy = true;
        try {
          let cause;
          try { cause = String(key); }
          catch (error) { return reportFailure(sink, failure('invalid-input', 'key', errorCause(error))); }
          return reportFailure(sink, failure('unsupported-key', 'key', cause));
        } finally { busy = false; }
      }
      const item = frame().find(entry => entry.visible && entry.node.id === focusedId && entry.node.kind === 'button' && entry.node.events?.click);
      return { ok: true, event: item ? { id: item.node.id, event: item.node.events.click } : null };
    },
    replace(candidate) {
      check();
      busy = true;
      try {
        const next = snapshot(candidate, textOptions !== null, images);
        if (!next.ok) return reportFailure(sink, next);
        const cleanup = clearResources(false);
        if (cleanup) return reportFailure(sink, cleanup);
        active = next.document;
        textGeneration++;
        focusedId = null;
        return { ok: true };
      } finally { busy = false; }
    },
    dispose() {
      if (disposed && !busy) return;
      check();
      busy = true;
      disposed = true;
      try { return clearResources(true) ?? undefined; }
      finally {
        try { textOptions?.host?.[textFrameHooks]?.release(textFrameOwner); }
        finally { state.clear(); sink = null; busy = false; }
      }
    },
  };
  return { ok: true, instance };
}

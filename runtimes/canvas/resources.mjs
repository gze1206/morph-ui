// Experimental resource ownership prototype.
export function createResourceSlot(diagnosticSink = null, nodeId = null, onCompletion = null) {
  let disposed = false;
  let busy = false;
  let pending = null;
  let current = null;
  const released = new WeakSet();
  const cause = error => { try { return String(error?.message ?? error); } catch { return 'Unprintable thrown value.'; } };

  function run(allowDisposed, action) {
    if (busy) throw new Error('Resource slot does not support reentrant calls.');
    if (disposed && !allowDisposed) throw new Error('Resource slot is disposed.');
    busy = true;
    try { return action(); } finally { busy = false; }
  }
  function cancelPending() {
    const old = pending;
    pending = null;
    if (old) old.controller.abort();
  }
  function release(handle) {
    if (!released.has(handle.lease)) {
      released.add(handle.lease);
      handle.release.call(handle.lease);
    }
  }
  function take(lease) {
    if (!lease || (typeof lease !== 'object' && typeof lease !== 'function')) throw new TypeError('A resource lease is required.');
    const resource = lease.resource, releaseMethod = lease.release;
    if (resource == null || typeof releaseMethod !== 'function') throw new TypeError('A resource and release function are required.');
    return { lease, resource, release: releaseMethod };
  }
  function start(id, fallbackId, requestId = id) {
    const controller = new AbortController();
    const ticket = Object.freeze({ id, signal: controller.signal });
    pending = { ticket, controller, fallbackId, requestId };
    return ticket;
  }
  const diagnostic = (code, cause, severity = 'error') => ({
    kind: 'rejected', diagnostic: { code, severity, nodeId, field: 'resource', cause },
  });
  function cleanup() {
    const errors = [];
    try { cancelPending(); } catch (error) { errors.push(cause(error)); }
    const old = current;
    current = null;
    try { if (old) release(old); } catch (error) { errors.push(cause(error)); }
    return errors.length ? diagnostic('resource-release-failed', errors.join('; ')) : undefined;
  }
  return {
    get current() { return run(false, () => current?.resource ?? null); },
    get currentId() { return run(false, () => current?.id ?? null); },
    get currentRequestId() { return run(false, () => current?.requestId ?? null); },
    begin(id, options = {}) {
      return run(false, () => {
        const fallbackId = options?.fallbackId;
        if (typeof id !== 'string' || !id) throw new TypeError('A resource ID is required.');
        if (fallbackId !== undefined && (typeof fallbackId !== 'string' || !fallbackId)) throw new TypeError('Fallback ID must be a nonempty string.');
        cancelPending();
        return start(id, fallbackId);
      });
    },
    complete(ticket, result) {
      return run(true, () => {
        if (onCompletion) onCompletion(!disposed && pending?.ticket === ticket);
        let kind, handle;
        try {
          kind = result?.kind;
          if (!['success', 'failure', 'cancelled'].includes(kind)) throw new TypeError('A valid resource result is required.');
          handle = kind === 'success' ? take(result.lease) : null;
        } catch (error) { return diagnostic('resource-invalid', cause(error)); }
        if (disposed || !pending || pending.ticket !== ticket) {
          try { if (handle && current?.lease !== handle.lease) release(handle); }
          catch (error) { return diagnostic('resource-release-failed', cause(error)); }
          return { kind: 'ignored' };
        }
        if (handle && released.has(handle.lease)) return diagnostic('resource-invalid', 'The resource lease was already released.');
        const request = pending;
        let failureCause;
        if (kind === 'failure') {
          try { failureCause = String(result.cause); }
          catch (error) { return diagnostic('resource-invalid', cause(error)); }
        }
        pending = null;
        if (kind === 'success') {
          if (current?.lease !== handle.lease) {
            const previous = current;
            current = null;
            try { if (previous) release(previous); }
            catch (error) {
              const errors = [cause(error)];
              try { release(handle); } catch (cleanupError) { errors.push(cause(cleanupError)); }
              return diagnostic('resource-release-failed', errors.join('; '));
            }
            current = handle;
          }
          current.id = request.ticket.id;
          current.requestId = request.requestId;
          return { kind: 'applied' };
        }
        if (kind === 'cancelled') {
          request.controller.abort();
          return diagnostic('resource-cancelled', request.ticket.id, 'warning');
        }
        if (request.fallbackId !== undefined) {
          const original = `Resource failure: ${failureCause}; fallback: ${request.fallbackId}`;
          if (!diagnosticSink) return diagnostic('diagnostic-required', `${original}; diagnostic sink required.`);
          try { diagnosticSink({ code: 'resource-fallback', severity: 'warning', nodeId, field: 'resource', cause: request.fallbackId }); }
          catch (error) { return diagnostic('diagnostic-sink-failed', `${original}; diagnostic sink failed: ${cause(error)}`); }
          return { kind: 'retry', ticket: start(request.fallbackId, undefined, request.requestId) };
        }
        return diagnostic('resource-failed', failureCause);
      });
    },
    cancel() {
      return run(false, () => {
        if (!pending) return { kind: 'ignored' };
        const id = pending.ticket.id;
        cancelPending();
        return diagnostic('resource-cancelled', id, 'warning');
      });
    },
    reset() {
      return run(false, cleanup);
    },
    dispose() {
      if (disposed && !busy) return;
      return run(false, () => {
        disposed = true;
        try { return cleanup(); } finally { diagnosticSink = null; onCompletion = null; }
      });
    },
  };
}

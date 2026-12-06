// Experimental resource ownership prototype.
export function createResourceSlot() {
  let disposed = false;
  let busy = false;
  let pending = null;
  let current = null;
  const released = new WeakSet();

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
    kind: 'rejected', diagnostic: { code, severity, nodeId: null, field: 'resource', cause },
  });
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
        const kind = result?.kind;
        if (!['success', 'failure', 'cancelled'].includes(kind)) throw new TypeError('A valid resource result is required.');
        const handle = kind === 'success' ? take(result.lease) : null;
        if (disposed || !pending || pending.ticket !== ticket) {
          if (handle && current?.lease !== handle.lease) release(handle);
          return { kind: 'ignored' };
        }
        if (handle && released.has(handle.lease)) throw new TypeError('The resource lease was already released.');
        const request = pending;
        pending = null;
        if (kind === 'success') {
          if (current?.lease !== handle.lease) {
            const previous = current;
            current = null;
            try { if (previous) release(previous); }
            catch (error) { try { release(handle); } catch (cleanup) { throw new AggregateError([error, cleanup], 'Resource release failed.'); } throw error; }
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
        if (request.fallbackId !== undefined) return { kind: 'retry', ticket: start(request.fallbackId, undefined, request.requestId) };
        return diagnostic('resource-failed', String(result.cause));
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
      return run(false, () => {
        try { cancelPending(); }
        finally { const old = current; current = null; if (old) release(old); }
      });
    },
    dispose() {
      if (disposed && !busy) return;
      run(false, () => {
        disposed = true;
        try { cancelPending(); }
        finally { const old = current; current = null; if (old) release(old); }
      });
    },
  };
}

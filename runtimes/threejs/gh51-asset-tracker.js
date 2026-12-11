// Scoped to an isolated benchmark page. Failures count attempts, not unresolved fallbacks.
const activeLoaders = new WeakSet();
export function trackAssetLoads(loaderPrototype, timeoutMs) {
  if (!loaderPrototype || typeof loaderPrototype.load !== 'function' || !Number.isSafeInteger(timeoutMs) || timeoutMs < 1) throw new Error('Invalid asset tracker');
  if (activeLoaders.has(loaderPrototype)) throw new Error('Asset tracker already active');
  const original = loaderPrototype.load;
  let pending = 0, failures = 0, restored = false;
  const outcomes = [];
  const waiters = new Set();
  const snapshot = () => ({pending, failures, outcomes: [...outcomes]});
  function notify() {
    if (pending !== 0) return;
    for (const waiter of waiters) { clearTimeout(waiter.timer); waiter.resolve(snapshot()); }
    waiters.clear();
  }
  function wrapped(url, onLoad, onProgress, onError) {
    pending++;
    let finished = false;
    function finish(callback, failed, args) {
      if (finished) return;
      finished = true;
      if (failed) failures++;
      outcomes.push({url: String(url), status: failed ? 'failed' : 'loaded'});
      try { callback?.(...args); } finally { pending--; notify(); }
    }
    try {
      return original.call(this, url, (...args) => finish(onLoad, false, args), onProgress,
        (...args) => finish(onError, true, args));
    } catch (error) {
      if (!finished) { finished = true; failures++; outcomes.push({url: String(url), status: 'failed'}); pending--; notify(); }
      throw error;
    }
  }
  activeLoaders.add(loaderPrototype);
  loaderPrototype.load = wrapped;
  return {
    snapshot,
    wait() {
      if (restored) return Promise.reject(new Error('Asset tracker restored'));
      if (pending === 0) return Promise.resolve(snapshot());
      return new Promise((resolve, reject) => {
        const waiter = {resolve, timer: null};
        waiter.timer = setTimeout(() => { waiters.delete(waiter); reject(new Error('Asset load timeout')); }, timeoutMs);
        waiters.add(waiter);
      });
    },
    restore() {
      if (restored) return;
      restored = true;
      activeLoaders.delete(loaderPrototype);
      if (loaderPrototype.load !== wrapped) throw new Error('Asset tracker replaced by another observer');
      loaderPrototype.load = original;
    },
  };
}

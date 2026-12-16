const frameHooks = Symbol.for('morph.canvas.text.frame');

/** Browser Canvas text host. Font IDs are CSS font-family expressions. */
export function createBrowserTextHost(context, fonts = globalThis.document?.fonts) {
  if (!context || typeof context.measureText !== 'function' || !fonts || typeof fonts.check !== 'function' || typeof fonts.load !== 'function') {
    throw new TypeError('A Canvas 2D context and FontFaceSet are required.');
  }
  const font = policy => `${(policy.fontSize ?? 16) * (policy.scale ?? 1)}px ${policy.fontId}`;
  const entries = new Map();
  const maxCompleted = 128;
  const lastFrames = new Map();
  const frames = [];
  const pinned = key => [...lastFrames.values()].some(frame => frame.has(key)) || frames.some(frame => frame.keys.has(key));
  function trim() {
    let completed = 0;
    for (const entry of entries.values()) if (entry.state !== 'pending') completed++;
    for (const [key, entry] of entries) {
      if (completed <= maxCompleted) break;
      if (entry.state !== 'pending' && !pinned(key)) { entries.delete(key); completed--; }
    }
  }
  function keyFor(fontId, text, policy) {
    const descriptor = font({ ...policy, fontId });
    return { descriptor, key: JSON.stringify([descriptor, text]) };
  }
  function request(fontId, text, policy = {}) {
    const { descriptor, key } = keyFor(fontId, text, policy);
    if (frames.length) frames.at(-1).keys.add(key);
    let entry = entries.get(key);
    if (entry) { entries.delete(key); entries.set(key, entry); }
    if (!entry) {
      entry = { state: 'pending', descriptor, text };
      try {
        entry.promise = Promise.resolve(fonts.load(descriptor, text)).then(
          () => { entry.state = 'loaded'; trim(); },
          error => { entry.state = 'failed'; entry.cause = String(error); trim(); },
        );
      } catch (error) { entry.state = 'failed'; entry.cause = String(error); entry.promise = Promise.resolve(); }
      entries.set(key, entry);
      trim();
    }
    return entry;
  }
  return {
    get cacheSize() { return entries.size; },
    clear() { entries.clear(); for (const frame of lastFrames.values()) frame.clear(); for (const frame of frames) frame.keys.clear(); },
    [frameHooks]: {
      begin(owner) { const frame = {owner, keys:new Set()}; frames.push(frame); return frame; },
      end(frame) {
        if (frames.at(-1) !== frame) throw new Error('Text host frame order mismatch.');
        frames.pop(); lastFrames.set(frame.owner, frame.keys); trim();
      },
      release(owner) { lastFrames.delete(owner); trim(); },
    },
    prepare(fontId, text, policy = {}) { return request(fontId, text, policy).promise; },
    status(fontId, text, policy = {}) {
      if (typeof text !== 'string') throw new TypeError('Font readiness requires the displayed text.');
      const { descriptor, key } = keyFor(fontId, text, policy);
      if (!entries.has(key) && fonts.check(descriptor, text)) return 'ready';
      const entry = request(fontId, text, policy);
      if (entry.state === 'failed') return { status: 'failed', cause: entry.cause };
      if (entry.state !== 'loaded') return 'pending';
      return fonts.check(entry.descriptor, text) ? 'ready' : 'pending';
    },
    measure(policy, text) {
      context.font = font(policy);
      return { width: Math.min(context.measureText(text).width, policy.wrapWidth), height: (policy.fontSize ?? 16) * policy.scale };
    },
    draw(policy, text, size, box, target, style) {
      if (policy.wrapWidth <= 0 || !text) return;
      target.font = font(policy);
      target.fillStyle = style.color;
      target.textAlign = style.textAlign;
      target.textBaseline = 'top';
      const x = style.textAlign === 'center' ? box.x + box.width / 2 : style.textAlign === 'right' ? box.x + box.width : box.x;
      const y = style.verticalAlign === 'middle' ? box.y + (box.height - size.height) / 2 : style.verticalAlign === 'bottom' ? box.y + box.height - size.height : box.y;
      target.fillText(text, x, y, policy.wrapWidth);
    },
  };
}

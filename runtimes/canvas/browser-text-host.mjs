/** Browser Canvas text host. Font IDs are CSS font-family expressions. */
export function createBrowserTextHost(context, fonts = globalThis.document?.fonts) {
  if (!context || typeof context.measureText !== 'function' || !fonts || typeof fonts.check !== 'function' || typeof fonts.load !== 'function') {
    throw new TypeError('A Canvas 2D context and FontFaceSet are required.');
  }
  const font = policy => `${(policy.fontSize ?? 16) * (policy.scale ?? 1)}px ${policy.fontId}`;
  const entries = new Map();
  function request(fontId, text, policy = {}) {
    const descriptor = font({ ...policy, fontId });
    const key = JSON.stringify([descriptor, text]);
    let entry = entries.get(key);
    if (!entry) {
      entry = { state: 'pending', descriptor, text };
      try {
        entry.promise = Promise.resolve(fonts.load(descriptor, text)).then(
          () => { entry.state = 'loaded'; },
          error => { entry.state = 'failed'; entry.cause = String(error); },
        );
      } catch (error) { entry.state = 'failed'; entry.cause = String(error); entry.promise = Promise.resolve(); }
      entries.set(key, entry);
      if (entries.size > 128) entries.delete(entries.keys().next().value);
    }
    return entry;
  }
  return {
    prepare(fontId, text, policy = {}) { return request(fontId, text, policy).promise; },
    status(fontId, text, policy = {}) {
      if (typeof text !== 'string') throw new TypeError('Font readiness requires the displayed text.');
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

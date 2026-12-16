/** Browser Canvas text host. Font IDs are CSS font-family expressions. */
export function createBrowserTextHost(context, fonts = globalThis.document?.fonts) {
  if (!context || typeof context.measureText !== 'function' || !fonts || typeof fonts.check !== 'function') {
    throw new TypeError('A Canvas 2D context and FontFaceSet are required.');
  }
  const font = policy => `${policy.fontSize * policy.scale}px ${policy.fontId}`;
  return {
    status(fontId) { return fonts.check(`16px ${fontId}`) ? 'ready' : 'pending'; },
    measure(policy, text) {
      context.font = font(policy);
      return { width: Math.min(context.measureText(text).width, policy.wrapWidth), height: policy.fontSize * policy.scale };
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

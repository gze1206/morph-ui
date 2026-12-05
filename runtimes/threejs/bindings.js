export function bindingKeys(bind = {}) {
  const keys = new Set();
  for (const match of (bind.text || '').matchAll(/\{([^{}]+)\}/g)) keys.add(match[1]);
  if (bind.width) keys.add(bind.width);
  if (bind.visible) keys.add(bind.visible);
  if (bind.image) keys.add(bind.image);
  return keys;
}

export function parseColor(value, fallback = '#00000000') {
  const color = value || fallback;
  return {rgb: color.slice(0, 7), opacity: color.length === 9 ? parseInt(color.slice(7), 16) / 255 : 1};
}

export function absoluteLayout(layout, parentX = 0, parentY = 0) {
  return {...layout, x: parentX + layout.x, y: parentY + layout.y};
}

export function clickEvent(node) {
  return node.events?.click ? {id: node.id, event: node.events.click} : null;
}

export function sliceAxis(size, source, start, end) {
  const sum = start + end;
  const sourceScale = sum > source && sum ? source / sum : 1;
  start *= sourceScale; end *= sourceScale;
  const scale = start + end > size && start + end ? size / (start + end) : 1;
  return {positions: [0, start * scale, size - end * scale, size], uv: [0, start / source, 1 - end / source, 1]};
}

export function resolveBinding(node, state) {
  const bind = node.bind || {};
  const value = bind.width == null ? undefined : state[bind.width];
  const ratio = typeof value === 'number' && Number.isFinite(value) ? Math.max(0, Math.min(1, value)) : 1;
  const visibleValue = bind.visible == null ? undefined : state[bind.visible];
  return {
    text: bind.text == null ? (node.text ?? (node.kind === 'icon' && !node.style?.image ? node.icon : null)) : bind.text.replace(/\{([^{}]+)\}/g, (_, key) => state[key] == null ? '' : String(state[key])),
    width: node.layout.width * ratio,
    visible: visibleValue == null ? true : Boolean(visibleValue),
    image: bind.image == null ? (node.style?.image ?? null) : (typeof state[bind.image] === 'string' && state[bind.image] ? state[bind.image] : (node.style?.image ?? null))
  };
}

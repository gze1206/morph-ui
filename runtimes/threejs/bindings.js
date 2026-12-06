export function bindingKeys(bind) {
  const keys = new Set();
  for (const match of (bind?.text || '').matchAll(/\{([^{}]+)\}/g)) keys.add(match[1]);
  if (bind?.width != null) keys.add(bind.width);
  if (bind?.visible != null) keys.add(bind.visible);
  if (bind?.image != null) keys.add(bind.image);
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

function stateValue(state, key) {
  return key != null && Object.hasOwn(state, key) ? state[key] : undefined;
}

export function resolveBinding(node, state) {
  const bind = node.bind || {};
  const value = stateValue(state, bind.width);
  const ratio = typeof value === 'number' && Number.isFinite(value) ? Math.max(0, Math.min(1, value)) : 1;
  const visibleValue = stateValue(state, bind.visible);
  const imageValue = stateValue(state, bind.image);
  return {
    text: bind.text == null
      ? (node.text ?? (node.kind === 'icon' && !node.style?.image ? node.icon : null))
      : bind.text.replace(/\{([^{}]+)\}/g, (_, key) => String(stateValue(state, key) ?? '')),
    width: node.layout.width * ratio,
    visible: visibleValue == null ? true : Boolean(visibleValue),
    image: typeof imageValue === 'string' && imageValue ? imageValue : (node.style?.image ?? null),
  };
}

export function textLayout(node, width, height, sourceWidth=Infinity, sourceHeight=Infinity) {
  const style=node.style || {}, button=node.kind==='button';
  const slice=button && (style.image || node.bind?.image) ? (style.imageSlice || [0,0,0,0]) : [0,0,0,0];
  const horizontal=sliceAxis(width,sourceWidth,slice[0],slice[2]).positions;
  const vertical=sliceAxis(height,sourceHeight,slice[1],slice[3]).positions;
  const left=horizontal[1], right=horizontal[2], top=vertical[1], bottom=vertical[2];
  const align=style.textAlign || (button?'center':'left');
  const valign=style.verticalAlign || (button?'middle':'top');
  const x=align==='center'?(left+right)/2:align==='right'?right:left;
  const y=valign==='middle'?(top+bottom)/2:valign==='bottom'?bottom:top;
  return {left,top,width:Math.max(0,right-left),height:Math.max(0,bottom-top),x,y,align,valign};
}

export function createBackgroundPool() {
  const colors = new Map();
  return value => {
    const key = value || '#00000000';
    if (!colors.has(key)) colors.set(key, Object.freeze(parseColor(key)));
    return colors.get(key);
  };
}

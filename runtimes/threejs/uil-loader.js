export function validateUil(doc) {
  const fail = message => { throw new Error(`Invalid UIL: ${message}`); };
  const number = n => typeof n === 'number' && Number.isFinite(n);
  if (!doc || doc.version !== 1 || typeof doc.name !== 'string' || !doc.viewport || !number(doc.viewport.width) || !number(doc.viewport.height) || doc.viewport.width <= 0 || doc.viewport.height <= 0) fail('document');
  const ids = new Set();
  function visit(n) {
    if (!n || typeof n.id !== 'string' || !n.id || ids.has(n.id)) fail('id');
    ids.add(n.id);
    if (!['panel','grid','label','button','icon'].includes(n.kind)) fail('kind');
    if (!n.layout || !['x','y','width','height'].every(k => number(n.layout[k])) || n.layout.width < 0 || n.layout.height < 0) fail('layout');
    if (['label','button'].includes(n.kind) && typeof n.text !== 'string') fail('text');
    if (n.kind === 'icon' && typeof n.icon !== 'string') fail('icon');
    if (n.style != null && (typeof n.style !== 'object' || ['background','color','imageTint'].some(k => n.style[k] != null && !/^#[0-9a-f]{6}([0-9a-f]{2})?$/i.test(n.style[k])) || (n.style.textAlign != null && !['left','center','right'].includes(n.style.textAlign)) || (n.style.verticalAlign != null && !['top','middle','bottom'].includes(n.style.verticalAlign)) || (n.style.fontSize != null && (!number(n.style.fontSize) || n.style.fontSize <= 0)) || (n.style.image != null && typeof n.style.image !== 'string') || (n.style.imageSlice != null && (!Array.isArray(n.style.imageSlice) || n.style.imageSlice.length !== 4 || !n.style.imageSlice.every(x => number(x) && x >= 0))))) fail('style');
    if (n.style?.clip != null && typeof n.style.clip !== 'boolean') fail('clip');
    if (Object.hasOwn(n, 'events')) {
      const events = n.events;
      if (!events || typeof events !== 'object' || Array.isArray(events)
          || (Object.hasOwn(events, 'click') && typeof events.click !== 'string')) fail('events');
    }
    if (n.bind != null && (typeof n.bind !== 'object' || Array.isArray(n.bind) || ['text','width','visible','image'].some(k => n.bind[k] != null && typeof n.bind[k] !== 'string'))) fail('bind');
    if (n.kind === 'grid' && (!n.grid || !['columns','cellWidth','cellHeight','gapX','gapY'].every(k => number(n.grid[k])))) fail('grid');
    if (n.children != null && !Array.isArray(n.children)) fail('children');
    (n.children || []).forEach(visit);
  }
  if (!doc.root || doc.root.kind !== 'panel') fail('root');
  visit(doc.root); return doc;
}
export async function loadUil(url) {
  const response = await fetch(url, {cache:'no-store'});
  if (!response.ok) throw new Error(`HTTP ${response.status}`);
  const text = await response.text();
  return { text, document: validateUil(JSON.parse(text)) };
}

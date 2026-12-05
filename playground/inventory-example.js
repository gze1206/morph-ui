export function applyExample(source) {
  return source.replace(/let columns = \d+/, 'let columns = 6')
    .replace(/let sortOptions = \[([^\]]*)\]/, (all, items) => /SortKey\.Rarity\b/.test(items) ? all : `let sortOptions = [${items}; "등급순", SortKey.Rarity]`);
}

export function sortLabelForEvent(document, detail) {
  if (!detail?.event?.startsWith('sort:') || !document?.root) return null;
  const visit = node => node.id === detail.id && node.events?.click === detail.event ? node.text : (node.children || []).map(visit).find(x => x !== null && x !== undefined) ?? null;
  return visit(document.root);
}

const grades = ['common','uncommon','rare','epic','legendary'];
export function sampleItems(catalog) {
  return catalog.slice(0, 24).map((item, index) => ({...item, rarity: grades[index % grades.length], quantity: 1 + index % 5}));
}
export function sampleState(items) {
  const state = {detail:'아이템을 선택한다', sortLabel:'정렬 전'};
  items.forEach((item, index) => { state[`slotIcon${index}`] = `/games/assets/items/${item.id}.png`; state[`slotFrame${index}`] = `/games/assets/ui/rarity/small-${item.rarity}.png`; });
  return state;
}
export function sortItems(items, key, descending) {
  return [...items].sort((a,b) => {
    const compare = key === 'rarity' ? grades.indexOf(a.rarity)-grades.indexOf(b.rarity) : key === 'quantity' ? a.quantity-b.quantity : a.name.localeCompare(b.name, 'ko');
    return compare === 0 ? a.name.localeCompare(b.name, 'ko') : descending ? -compare : compare;
  });
}

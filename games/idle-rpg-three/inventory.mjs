export const rarities = ['common', 'uncommon', 'rare', 'epic', 'legendary'];
export const rarityNames = { common:'일반', uncommon:'고급', rare:'희귀', epic:'영웅', legendary:'전설' };
export const itemKey = item => `${item.id}:${item.rarity}`;
export function initialInventory(catalog) {
  return catalog.slice(0, 4).map(item => ({...item, rarity:item.defaultRarity, quantity:item.id==='potion'?2:1}));
}
export function addDrop(items, stage, catalog) {
  const index=(stage-1)%Math.min(16,catalog.length);
  const base=catalog[index];
  if (!base) return items;
  const rarity=rarities[index%rarities.length];
  const drop={...base,rarity,quantity:1};
  const found=items.find(item=>itemKey(item)===itemKey(drop));
  return found ? items.map(item=>itemKey(item)===itemKey(drop)?{...item,quantity:item.quantity+1}:item) : [...items,drop];
}
export function nextSort(currentMode, direction, nextMode) {
  if (!['name','quantity','grade'].includes(nextMode)) return null;
  if (currentMode===nextMode) return {mode:nextMode,direction:direction==='asc'?'desc':'asc'};
  return {mode:nextMode,direction:nextMode==='name'?'asc':'desc'};
}
export function sortInventory(items, mode, direction='asc') {
  const compare = mode==='grade' ? (a,b)=>rarities.indexOf(a.rarity)-rarities.indexOf(b.rarity) : mode==='quantity' ? (a,b)=>a.quantity-b.quantity : (a,b)=>a.name.localeCompare(b.name,'ko');
  const sign=direction==='desc'?-1:1;
  return [...items].sort((a,b)=>sign*compare(a,b) || a.name.localeCompare(b.name,'ko'));
}
export function useItem(items, key, hp) {
  const item=items.find(entry=>itemKey(entry)===key);
  if (!item || !['potion','healthsmall','healthmedium','healthlarge'].includes(item.id) || hp>=100) return {items,hp,used:false};
  return {items:items.flatMap(entry=>itemKey(entry)!==key?[entry]:entry.quantity>1?[{...entry,quantity:entry.quantity-1}]:[]),hp:Math.min(100,hp+30),used:true};
}

export function slotCountFromUil(document) {
  let max=-1;
  function visit(node) {
    if (!node || typeof node!=='object') return;
    const match=/^inventory\.select\.(\d+)$/.exec(node.events?.click ?? '');
    if(match) max=Math.max(max,Number(match[1]));
    for(const child of node.children ?? []) visit(child);
  }
  visit(document?.root);
  return max+1;
}

export function slotImageBindings(items, slotCount) {
  const bindings={};
  for(let i=0;i<slotCount;i++) {
    const slot=items[i];
    bindings[`slotIcon${i}`]=slot ? `../games/assets/items/${slot.id}.png` : '';
    bindings[`slotFrame${i}`]=slot ? `../games/assets/ui/rarity/${slot.rarity}.png` : '';
  }
  return bindings;
}

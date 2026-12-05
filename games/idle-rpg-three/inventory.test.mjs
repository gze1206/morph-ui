import { test } from 'node:test';
import { strict as assert } from 'node:assert';
import { readFile } from 'node:fs/promises';
import { initialInventory, addDrop, sortInventory, useItem, itemKey, nextSort, slotCountFromUil, slotImageBindings } from './inventory.mjs';
const catalog=JSON.parse(await readFile(new URL('../assets/items/index.json',import.meta.url),'utf8'));
test('드롭이 메타데이터 이름과 등급을 사용하고 보유 수량을 늘린다', () => {
  let items=initialInventory(catalog); items=addDrop(items,1,catalog);
  for(let stage=2;stage<=80;stage++) items=addDrop(items,stage,catalog);assert.equal(items.length,19);
  assert.equal(items[0].name,catalog[0].name); assert.equal(items[0].rarity,catalog[0].defaultRarity);assert.equal(items[0].quantity,6);
});
test('이름과 등급은 방향에 맞게 정렬하고 동률은 이름순이다', () => {
  const items=[{name:'가',rarity:'rare',quantity:1},{name:'나',rarity:'legendary',quantity:3},{name:'다',rarity:'rare',quantity:2}];
  assert.deepEqual(sortInventory(items,'grade','desc').map(x=>x.name),['나','가','다']);
  assert.deepEqual(sortInventory(items,'grade','asc').map(x=>x.name),['가','다','나']);
  assert.deepEqual(sortInventory(items,'name','desc').map(x=>x.name),['다','나','가']);
  assert.deepEqual(sortInventory(items,'quantity','asc').map(x=>x.quantity),[1,2,3]);
});
test('포션을 사용하면 수량이 줄고 체력이 회복된다', () => {
  const before=initialInventory(catalog), potion=before.find(x=>x.id==='potion');const result=useItem(before,itemKey(potion),85);
  assert.equal(result.hp,100);assert.equal(result.items.find(x=>x.id==='potion').quantity,1);
  assert.equal(useItem(before,itemKey(potion),100).used,false);
});

test('같은 정렬을 다시 선택하면 방향이 바뀌고 등급은 높은 순서부터 시작한다', () => {
  assert.deepEqual(nextSort(null,'asc','grade'),{mode:'grade',direction:'desc'});
  assert.deepEqual(nextSort('grade','desc','grade'),{mode:'grade',direction:'asc'});
  assert.deepEqual(nextSort('grade','asc','name'),{mode:'name',direction:'asc'});
  assert.equal(nextSort('name','asc','unknown'),null);
});

test('UIL 트리에서 슬롯 이벤트 수를 읽어 새 문서에 맞게 상태를 갱신한다', () => {
  const doc={root:{children:[{events:{click:'inventory.select.0'}},{children:[{events:{click:'inventory.select.5'}}]}]}};
  assert.equal(slotCountFromUil(doc),6);assert.equal(slotCountFromUil({root:{children:[]}}),0);
});

test('빈 슬롯은 아이콘과 등급 프레임을 비운다', () => {
  const slots=slotImageBindings([{id:'potion',rarity:'rare'}],2);
  assert.equal(slots.slotIcon0,'../games/assets/items/potion.png');
  assert.equal(slots.slotFrame0,'../games/assets/ui/rarity/rare.png');
  assert.equal(slots.slotIcon1,''); assert.equal(slots.slotFrame1,'');
});

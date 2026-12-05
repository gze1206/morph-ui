import {test} from 'node:test';
import assert from 'node:assert/strict';
import {readFile, access} from 'node:fs/promises';
import {sampleItems, sampleState, sortItems} from './sample-inventory.js';

test('sample inventory binds real game assets and supports sorting', async () => {
  const catalog=JSON.parse(await readFile(new URL('../games/assets/items/index.json',import.meta.url)));
  const items=sampleItems(catalog), state=sampleState(items);
  assert.equal(items.length,24);
  assert.equal(new Set(items.map(item=>item.rarity)).size,5);
  for (let i=0;i<items.length;i++) {
    for (const path of [state[`slotIcon${i}`],state[`slotFrame${i}`]]) await access(new URL(`..${path}`,import.meta.url));
  }
  const sorted=sortItems(items,'rarity',false);
  assert.notDeepEqual(sorted,items);
  assert.equal(sorted[0].rarity,'common');
});

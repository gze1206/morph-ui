import {test} from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {applyExample, sortLabelForEvent} from './inventory-example.js';

test('example edits only panel settings and is idempotent', async () => {
  const source=await readFile(new URL('../demo/inventory/InventoryPanel.fs',import.meta.url),'utf8');
  const patched=applyExample(source);
  assert.match(patched,/let columns = 6/);
  assert.match(patched,/"등급순", SortKey\.Rarity/);
  assert.equal(applyExample(patched),patched);
});

test('sort direction uses the clicked label rather than the sort key', () => {
  const document={root:{id:'root',children:[{id:'rare',text:'레어도순',events:{click:'sort:rarity'}}]}};
  assert.equal(sortLabelForEvent(document,{id:'rare',event:'sort:rarity'}),'레어도순');
  assert.equal(sortLabelForEvent(document,{id:'rare',event:'inventory.use'}),null);
});

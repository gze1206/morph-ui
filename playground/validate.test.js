import {test} from 'node:test';
import assert from 'node:assert/strict';
import {diagnostics} from './validate.js';
const doc = () => ({version:1,name:'test',viewport:{width:100,height:100},root:{id:'root',kind:'panel',layout:{x:0,y:0,width:100,height:100},children:[{id:'child',kind:'panel',layout:{x:90,y:90,width:20,height:20}}]}});
test('nested overflow yields error horizontally and warning vertically', () => {
  assert.deepEqual(diagnostics(doc()).map(x => x.severity), ['error','warning']);
});
test('invalid UIL is an error', () => assert.equal(diagnostics({})[0].severity,'error'));
test('inside viewport has no diagnostics', () => { const d=doc(); d.root.children[0].layout={x:0,y:0,width:20,height:20}; assert.deepEqual(diagnostics(d),[]); });

import {test} from 'node:test';
import assert from 'node:assert/strict';
import {validatedBindingAnalysis} from './binding-analysis.js';
const doc = {root:{id:'root',bind:{text:'{a} {b}',width:'a'},children:[]}};
const valid = [['a','root','text'],['b','root','text'],['a','root','width']];
test('GH-28 AC-3 accepts complete analysis and rejects invalid data', () => {
  assert.deepEqual([...validatedBindingAnalysis(doc, valid).get('root')], ['a','b']);
  for (const bad of [null, valid.slice(1), [...valid,['x','root','text']], [...valid,['a','root','unknown']], [['a','other','text']]]) {
    assert.equal(validatedBindingAnalysis(doc,bad), null);
  }
});

test('GH-28 AC-3 rejects unrecognized binding properties', () => {
  const future = {root:{id:'root',bind:{future:'some-key'},children:[]}};
  assert.equal(validatedBindingAnalysis(future, []), null);
});

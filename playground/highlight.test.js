import {test} from 'node:test';
import {strict as assert} from 'node:assert';
import {tokenize,highlight} from './highlight.js';
test('F# tokens and nested comments preserve source',()=>{const s='let x = ui { size 42 } // comment\n(* a (* b *) c *) "hi" |> Module';const tokens=tokenize(s);assert.equal(tokens.map(t=>t.text).join(''),s);for(const kind of ['keyword','operation','number','comment','string','operator','type']) assert.ok(tokens.some(t=>t.kind===kind));});
test('markup is escaped',()=>assert.ok(highlight('"<script>&"').includes('&lt;script&gt;&amp;')));

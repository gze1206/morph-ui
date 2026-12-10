import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createCanvasBackend } from './backend.mjs';

const doc = () => ({ version: 1, name: 'test', viewport: {width: 100, height: 80}, root: {id:'root', kind:'panel', layout:{x:0,y:0,width:100,height:80}, children:[]} });
const context = () => ({save(){},restore(){},clearRect(){},beginPath(){},rect(){},clip(){},fillRect(){}});
const host = overrides => ({status(){return 'ready';}, measure(policy,text){return {width:Math.min(text.length * policy.scale,policy.wrapWidth),height:1};}, draw(){}, ...overrides});
const create = (textHost, diagnosticSink) => createCanvasBackend(doc(), { context:context(), diagnosticSink, text:{host:textHost,fontId:'main'}, required:[{name:'morph.text',version:1}] });

test('GH-46 AC-5 AC-17 text session replays shared widths and rejects foreign tokens and stale sessions', () => {
  const fixture = JSON.parse(readFileSync(new URL('../../tests/fixtures/backend-text-width.json', import.meta.url), 'utf8'));
  const drawn = [];
  const textHost = host({draw(policy,text,size){drawn.push({policy,text,size});}});
  const created = create(textHost);
  assert.equal(created.ok, true, JSON.stringify(created.diagnostic));
  const instance = created.instance;
  for (const item of fixture.cases) {
    const session = instance.createTextSession(textHost, {fontId:'main',scale:fixture.scale,wrapWidth:item.wrapWidth});
    const prepared = session.tryPrepare(fixture.text);
    assert.equal(prepared.ok, true);
    assert.equal(session.tryDraw(prepared.token).ok, true);
    assert.equal(drawn.at(-1).size.width, item.expectedWidth);
    assert.equal(drawn.at(-1).policy.wrapWidth, item.wrapWidth);
    assert.throws(() => session.tryDraw({}), /token/i);
    const other = instance.createTextSession(textHost, {fontId:'main',scale:1,wrapWidth:10});
    assert.throws(() => other.tryDraw(prepared.token), /token/i);
  }
  const old = instance.createTextSession(textHost, {fontId:'main',scale:1,wrapWidth:10});
  const token = old.tryPrepare('x').token;
  assert.equal(instance.replace(doc()).ok,true);
  assert.throws(() => old.tryDraw(token), /previous|generation/i);
  instance.dispose();
  assert.throws(() => old.tryPrepare('x'), /disposed/i);
});

test('GH-46 AC-5 AC-16 unobserved fallback is rejected before measure', () => {
  let measured = 0;
  const textHost = host({status(id){return id === 'main' ? {status:'failed',cause:'missing'} : 'ready';}, measure(){measured++;return {width:1,height:1};}});
  const created = create(textHost);
  assert.equal(created.ok, true, JSON.stringify(created.diagnostic));
  const session = created.instance.createTextSession(textHost, {fontId:'main',scale:1,wrapWidth:10}, 'fallback');
  const result = session.tryPrepare('x');
  assert.equal(result.ok, false);
  assert.equal(result.diagnostic.code, 'diagnostic-required');
  assert.equal(measured, 0);
  created.instance.dispose();
});

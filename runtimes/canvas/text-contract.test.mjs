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
    assert.equal(Object.isFrozen(prepared.token), true);
    assert.throws(() => { prepared.token.policy = { fontId: 'other' }; }, TypeError);
    assert.equal(session.tryDraw(prepared.token).ok, true);
    assert.equal(drawn.at(-1).size.width, item.expectedWidth);
    assert.equal(drawn.at(-1).policy.wrapWidth, item.wrapWidth);
    assert.throws(() => session.tryDraw({}), /token/i);
    const other = instance.createTextSession(textHost, {fontId:'main',scale:1,wrapWidth:10});
    assert.throws(() => other.tryDraw(prepared.token), /token/i);
  }
  const old = instance.createTextSession(textHost, {fontId:'main',scale:1,wrapWidth:10});
  const token = old.tryPrepare('x').token;
  assert.equal(instance.replace({ ...doc(), version: 99 }).ok,false);
  assert.equal(old.tryDraw(token).ok,true);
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

test('GH-46 AC-5 AC-16 observed fallback warns in order and guards host and sink reentrancy', () => {
  const seen = []; let instance, measured = 0, reentrant = 0;
  const textHost = host({
    status(id) { try { instance.getState('x'); } catch { reentrant++; } return id === 'main' ? {status:'failed',cause:'offline'} : 'ready'; },
    measure() { measured++; return {width:3,height:2}; },
  });
  const created = create(textHost, diagnostic => { seen.push(diagnostic); assert.throws(() => instance.dispose(), /reentrant/i); });
  assert.equal(created.ok,true); instance = created.instance;
  const session = instance.createTextSession(textHost, {fontId:'main',scale:2,wrapWidth:5}, 'fallback');
  const prepared = session.tryPrepare('x');
  assert.equal(prepared.ok,true);
  assert.deepEqual(seen.map(item => [item.code,item.cause]), [['font-unavailable','offline'],['font-fallback','fallback']]);
  assert.equal(measured,1); assert.equal(reentrant,2);
  instance.dispose();
});

test('GH-46 AC-5 AC-16 sink failure preserves causes and old capability is rejected', () => {
  let measured = 0;
  const textHost = host({status(id){return id === 'main' ? {status:'failed',cause:'offline'} : 'ready';},measure(){measured++;return {width:1,height:1};}});
  const old = createCanvasBackend(doc(), {context:context(),text:{host:textHost,fontId:'main'},required:[{name:'ext.morph.text',version:1}]});
  assert.equal(old.diagnostic.code,'unsupported-capability');
  const created = create(textHost, () => { throw null; });
  const session = created.instance.createTextSession(textHost,{fontId:'main',scale:1,wrapWidth:4},'fallback');
  const result = session.tryPrepare('x');
  assert.equal(result.diagnostic.code,'diagnostic-sink-failed');
  assert.match(result.diagnostic.cause,/offline/); assert.match(result.diagnostic.cause,/fallback/); assert.match(result.diagnostic.cause,/null/);
  assert.equal(measured,0);
  created.instance.dispose();
});

test('GH-46 AC-5 AC-16 text sessions replay shared diagnostic fixture', () => {
  const fixture = JSON.parse(readFileSync(new URL('../../tests/fixtures/backend-diagnostics.json', import.meta.url), 'utf8'));
  for (const item of fixture.filter(item => item.operation === 'font-fallback')) {
    const seen = []; let measured = 0;
    const textHost = host({status(id){return id === item.primaryId ? {status:'failed',cause:item.primaryCause} : 'ready';},measure(){measured++;return {width:1,height:1};}});
    const sink = item.sink === 'none' ? undefined : diagnostic => {
      seen.push(diagnostic);
      if ((item.sink === 'throw-first' && seen.length === 1) || (item.sink === 'throw-second' && seen.length === 2)) throw new Error('sink failed');
    };
    const created = create(textHost,sink);
    const session = created.instance.createTextSession(textHost,{fontId:item.primaryId,scale:1,wrapWidth:10},item.fallbackId);
    const result = session.tryPrepare(item.text);
    assert.equal(result.ok ? 'ok' : result.diagnostic.code,item.expectedCode,item.id);
    assert.deepEqual(seen.map(diagnostic => diagnostic.code),item.emittedCodes,item.id);
    assert.equal(measured,item.measured,item.id);
    for (const diagnostic of seen) { assert.equal(diagnostic.severity,'warning'); assert.equal(diagnostic.field,'font'); assert.equal(diagnostic.nodeId,null); }
    if (seen[0]) assert.equal(seen[0].cause,item.primaryCause);
    if (seen[1]) assert.equal(seen[1].cause,item.fallbackId);
    created.instance.dispose();
  }
});

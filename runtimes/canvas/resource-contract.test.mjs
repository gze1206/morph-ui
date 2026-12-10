import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createCanvasBackend } from './backend.mjs';
import { createPhaserBackend } from '../phaser/backend.mjs';

const doc = () => ({ version:1, name:'resource', viewport:{width:100,height:80}, root:{id:'root',kind:'panel',layout:{x:0,y:0,width:100,height:80},children:[]} });
const context = () => ({save(){},restore(){},clearRect(){},beginPath(){},rect(){},clip(){},fillRect(){},drawImage(){}});
const lease = () => ({resource:{},releases:0,release(){this.releases++;}});
function create(kind, sink) {
  const required = [{name:'morph.resource',version:1}];
  if (kind === 'canvas') return createCanvasBackend(doc(),{context:context(),diagnosticSink:sink,required});
  const image = {setOrigin(){},setCrop(){},setVisible(){},destroy(){}};
  const scene = {textures:{exists:()=>false,addCanvas:()=>({refresh(){}}),remove(){}},make:{image:()=>image},add:{existing(){}}};
  return createPhaserBackend(doc(),{scene,surface:{width:100,height:80,getContext:context},textureKey:'test',diagnosticSink:sink,required});
}
for (const kind of ['canvas','phaser']) {
  test(`GH-46 AC-6 AC-17 ${kind} resource token ownership and lifetime`, () => {
    const created = create(kind); assert.equal(created.ok,true,JSON.stringify(created.diagnostic));
    const instance = created.instance, a = instance.resourcesFor('a'), b = instance.resourcesFor('b');
    const ticket = a.begin('first'), owned = lease();
    assert.throws(() => b.completeSuccess(ticket,owned), /ticket/i);
    assert.equal(owned.releases,0);
    assert.throws(() => a.completeSuccess({},owned), /ticket/i);
    assert.equal(a.completeSuccess(ticket,owned).kind,'applied');
    assert.equal(a.current,owned); assert.equal(a.currentId,'first');
    const pending = a.begin('next'); assert.equal(instance.replace(doc()).ok,true);
    assert.equal(pending.signal.aborted,true); assert.equal(owned.releases,1);
    const late = lease(); assert.equal(a.completeSuccess(pending,late).kind,'ignored'); assert.equal(late.releases,1);
    assert.equal(a.completeSuccess(pending,late).kind,'ignored'); assert.equal(late.releases,1);
    const after = a.begin('last'); instance.dispose();
    assert.equal(after.signal.aborted,true); assert.equal(a.completeFailure(after,'late').kind,'ignored');
    assert.throws(() => a.begin('closed'), /disposed/i);
  });
  test(`GH-46 AC-6 AC-16 ${kind} common resource fallback diagnostics`, () => {
    const scenarios = JSON.parse(readFileSync(new URL('../../tests/fixtures/backend-diagnostics.json',import.meta.url),'utf8')).filter(x=>x.operation==='resource-fallback');
    for (const item of scenarios) {
      const events=[];
      const sink = item.sink === 'none' ? undefined : diagnostic => { events.push(diagnostic); if (item.sink === 'throw-first') throw new Error('sink failed'); };
      const created=create(kind,sink); assert.equal(created.ok,true,JSON.stringify(created.diagnostic));
      const slot=created.instance.resourcesFor('slot'), ticket=slot.begin(item.primaryId,{fallbackId:item.fallbackId});
      if (item.stale) slot.begin('next');
      const result=slot.completeFailure(ticket,item.primaryCause);
      assert.equal(result.kind === 'retry' || result.kind === 'ignored' ? result.kind : result.diagnostic.code,item.expectedCode,item.id);
      assert.deepEqual(events.map(x=>x.code),item.emittedCodes,item.id);
      if (result.kind==='retry') { const value=lease(); assert.equal(slot.completeSuccess(result.ticket,value).kind,'applied'); }
      created.instance.dispose();
    }
  });
}

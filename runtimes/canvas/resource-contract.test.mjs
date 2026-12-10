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

for (const kind of ['canvas','phaser']) {
  test(`GH-46 AC-6 ${kind} replays common resource lifecycle fixture`, () => {
    const fixture = JSON.parse(readFileSync(new URL('../../tests/fixtures/backend-resource-lifecycle.json',import.meta.url),'utf8'));
    for (const scenario of fixture) {
      const instance = create(kind).instance, slot = instance.resourcesFor('fixture');
      const tickets = new Map(), leases = new Map(), notifications = new Map();
      for (const step of scenario.steps) {
        if (step.lease && !leases.has(step.lease)) leases.set(step.lease,lease());
        if (step.op === 'begin') { const ticket=slot.begin(step.resource); tickets.set(step.ticket,ticket); notifications.set(step.ticket,0); ticket.onCancel(()=>notifications.set(step.ticket,notifications.get(step.ticket)+1)); }
        if (step.op === 'replace') { assert.equal(instance.replace(doc()).ok,true); assert.equal(tickets.get(step.ticket).signal.aborted,true); }
        if (step.op === 'dispose') { instance.dispose(); assert.equal(tickets.get(step.ticket).signal.aborted,true); }
        let result;
        if (step.op === 'success') result=slot.completeSuccess(tickets.get(step.ticket),leases.get(step.lease));
        if (step.op === 'failure') result=slot.completeFailure(tickets.get(step.ticket),step.cause);
        if (step.op === 'cancel') { result=slot.cancel(); assert.equal(tickets.get(step.ticket).signal.aborted,true); }
        if (step.expected) { assert.equal(result.kind.toLowerCase(),step.expected.toLowerCase(),scenario.id); assert.equal(Object.isFrozen(result),true); }
        if (step.code) assert.equal(result.diagnostic.code,step.code);
        if (step.releases !== undefined) assert.equal(leases.get(step.lease).releases,step.releases,scenario.id);
        if (['replace','dispose','cancel'].includes(step.op)) assert.equal(notifications.get(step.ticket),1,scenario.id);
      }
      instance.dispose();
    }
  });
  test(`GH-46 AC-6 ${kind} rejects invalid leases without consuming ownership`, () => {
    const instance=create(kind).instance, slot=instance.resourcesFor('slot');
    const ticket=slot.begin('item');
    assert.throws(() => slot.completeSuccess(ticket,null),TypeError);
    assert.throws(() => slot.completeSuccess(ticket,{}),TypeError);
    assert.throws(() => slot.completeSuccess(ticket,{get release(){throw null;}}),error => error instanceof TypeError && error.cause === null && /null/.test(error.message));
    assert.throws(() => slot.completeFailure(ticket,123),TypeError);
    assert.equal(ticket.signal.aborted,false);
    const generic = { releases:0, get resource(){throw new Error('generic lease resource inspected');}, release(){this.releases++;} };
    assert.equal(slot.completeSuccess(ticket,generic).kind,'applied');
    assert.equal(slot.current,generic); instance.dispose(); assert.equal(generic.releases,1);
  });
}

test('GH-46 AC-17 legacy image name is rejected and Phaser graphics provides generic resources', () => {
  const graphics={clear(){},fillStyle(){},fillRect(){},destroy(){}};
  const scene={add:{graphics:()=>graphics}};
  const previous=createCanvasBackend(doc(),{context:context(),images:true,required:[{name:'ext.morph.image',version:1}]});
  assert.equal(previous.diagnostic.code,'unsupported-capability');
  const created=createPhaserBackend(doc(),{scene,required:[{name:'morph.resource',version:1}]});
  assert.equal(created.ok,true);
  const slot=created.instance.resourcesFor('slot'), ticket=slot.begin('item'), value=lease();
  assert.equal(slot.completeSuccess(ticket,value).kind,'applied');
  assert.equal(slot.current,value); created.instance.dispose(); assert.equal(value.releases,1);
});

for (const kind of ['canvas','phaser']) {
  test(`GH-46 AC-6 ${kind} synchronous cancellation callbacks preserve errors and cleanup`, () => {
    const instance=create(kind).instance, slot=instance.resourcesFor('slot');
    const active=lease(); active.release=()=>{active.releases++;throw new Error('release failure');};
    assert.equal(slot.completeSuccess(slot.begin('active'),active).kind,'applied');
    const pending=slot.begin('pending'); let calls=0;
    pending.onCancel(()=>{calls++;throw new Error('cancel failure');});
    assert.throws(() => instance.replace(doc()), error => error instanceof AggregateError && error.errors.some(e=>e?.message==='cancel failure') && error.errors.some(e=>e?.message==='release failure'));
    assert.equal(calls,1); assert.equal(pending.signal.aborted,true); assert.equal(active.releases,1);
    assert.equal(instance.document.name,'resource');
    const retry=slot.begin('retry'); retry.onCancel(()=>{throw null;});
    let caught = false; try { slot.begin('new'); } catch (error) { caught = true; assert.equal(error,null); }
    assert.equal(caught,true); assert.equal(retry.signal.aborted,true);
    const next=slot.begin('after-error'); assert.equal(next.id,'after-error'); instance.dispose();
  });
  test(`GH-46 AC-6 ${kind} cancellation registrations can be removed and run once`, () => {
    const instance=create(kind).instance, slot=instance.resourcesFor('slot'), ticket=slot.begin('first');
    let calls=0; const unsubscribe=ticket.onCancel(()=>calls++); unsubscribe();
    ticket.onCancel(()=>{calls++; assert.throws(()=>slot.begin('nested'),/reentrant/i);});
    assert.equal(slot.cancel().diagnostic.code,'resource-cancelled');
    assert.equal(calls,1); assert.equal(ticket.signal.aborted,true);
    ticket.onCancel(()=>calls++); assert.equal(calls,2); instance.dispose();
  });
}

for (const kind of ['canvas','phaser']) {
  test(`GH-46 AC-6 ${kind} explicit cancellation and disposal preserve callback exceptions`, () => {
    const instance=create(kind).instance, slot=instance.resourcesFor('slot');
    const first=slot.begin('first'); let called=0;
    first.onCancel(()=>called++);
    assert.equal(slot.completeCancelled(first).diagnostic.code,'resource-cancelled');
    assert.equal(called,1); assert.equal(first.signal.aborted,true);
    const second=slot.begin('second'); second.onCancel(()=>{throw undefined;});
    let caught=false; try { instance.dispose(); } catch (error) { caught=true; assert.equal(error,undefined); }
    assert.equal(caught,true); assert.equal(second.signal.aborted,true);
    assert.throws(()=>slot.begin('closed'),/disposed/i);
  });
}

for (const kind of ['canvas','phaser']) {
  test(`GH-46 AC-6 ${kind} immediate cancellation callback cannot dispose its instance`, () => {
    const instance=create(kind).instance, slot=instance.resourcesFor('slot'), ticket=slot.begin('x');
    slot.cancel();
    ticket.onCancel(()=>assert.throws(()=>instance.dispose(),/reentrant/i));
    assert.equal(instance.document.name,'resource');
    instance.dispose();
  });
  test(`GH-46 AC-6 ${kind} keeps all callback errors and still cleans other slots`, () => {
    const instance=create(kind).instance, a=instance.resourcesFor('a'), b=instance.resourcesFor('b');
    const pending=a.begin('x'), active=lease(); b.completeSuccess(b.begin('y'),active);
    const errors=[null,undefined]; pending.onCancel(()=>{throw errors[0];}); pending.onCancel(()=>{throw errors[1];});
    assert.throws(()=>instance.replace(doc()), error => error instanceof AggregateError && error.errors.length===2 && error.errors[0]===null && error.errors[1]===undefined);
    assert.equal(active.releases,1); assert.equal(instance.document.name,'resource');
    instance.dispose();
  });
}

for (const kind of ['canvas','phaser']) {
  test(`GH-46 AC-6 ${kind} failed begin preserves active lease and leaves no new ticket`, () => {
    const instance=create(kind).instance, slot=instance.resourcesFor('slot'), active=lease();
    slot.completeSuccess(slot.begin('active'),active);
    const pending=slot.begin('pending'); pending.onCancel(()=>{throw new Error('cancel failure');});
    assert.throws(()=>slot.begin('new'),/cancel failure/);
    assert.equal(pending.signal.aborted,true); assert.equal(slot.current,active); assert.equal(slot.currentId,'active'); assert.equal(active.releases,0);
    const late=lease(); assert.equal(slot.completeSuccess(pending,late).kind,'ignored'); assert.equal(late.releases,1);
    assert.equal(slot.begin('retry').id,'retry'); instance.dispose(); assert.equal(active.releases,1);
  });
}

test('GH-46 AC-6 image lease resource is captured once per frame', () => {
  let reads=0, drawn;
  const source=doc(); source.root.style={image:'image'};
  const ctx=context(); ctx.drawImage = resource => { drawn=resource; };
  const created=createCanvasBackend(source,{context:ctx,images:true,required:[{name:'morph.resource',version:1}]});
  const slot=created.instance.resourcesFor('root'), image={};
  const value={get resource(){reads++; return reads===1 ? image : null;},release(){}};
  assert.equal(slot.completeSuccess(slot.begin('image'),value).kind,'applied');
  assert.equal(created.instance.render().ok,true);
  assert.equal(reads,1); assert.equal(drawn,image);
  created.instance.dispose();
});

for (const kind of ['canvas','phaser']) {
  test(`GH-46 AC-6 ${kind} legacy completion rejects foreign tickets before ownership transfer`, () => {
    const instance=create(kind).instance, left=instance.resourcesFor('left'), right=instance.resourcesFor('right');
    const ticket=left.begin('left'), incoming=lease();
    assert.throws(()=>right.complete(ticket,{kind:'success',lease:incoming}),/ticket/i);
    assert.throws(()=>right.complete({}, {kind:'success',lease:incoming}),/ticket/i);
    assert.equal(incoming.releases,0); assert.equal(left.completeSuccess(ticket,incoming).kind,'applied');
    instance.dispose(); assert.equal(incoming.releases,1);
  });
  test(`GH-46 AC-6 ${kind} callback cannot unsubscribe itself during cancellation`, () => {
    const instance=create(kind).instance, slot=instance.resourcesFor('slot'), ticket=slot.begin('pending');
    let unsubscribe; unsubscribe=ticket.onCancel(()=>unsubscribe());
    assert.throws(()=>slot.cancel(),/reentrant/i); assert.equal(ticket.signal.aborted,true);
    assert.equal(slot.cancel().kind,'ignored'); instance.dispose();
  });
  test(`GH-46 AC-6 ${kind} missing image resource is invalid instead of pending`, () => {
    const source=doc(); source.root.style={image:'image'};
    const opts={images:true,required:[{name:'morph.resource',version:1}]};
    let created;
    if (kind==='canvas') created=createCanvasBackend(source,{...opts,context:context()});
    else {
      const image={setOrigin(){},setCrop(){},setVisible(){},destroy(){}};
      const scene={textures:{exists:()=>false,addCanvas:()=>({refresh(){}}),remove(){}},make:{image:()=>image},add:{existing(){}}};
      created=createPhaserBackend(source,{...opts,scene,surface:{width:100,height:80,getContext:context},textureKey:'missing'});
    }
    assert.equal(created.ok,true);
    const slot=created.instance.resourcesFor('root'), pending=created.instance.render();
    assert.equal(pending.diagnostic.code,'resource-pending');
    for (const resource of [undefined,null]) {
      const incoming={resource,release(){}};
      assert.equal(slot.completeSuccess(slot.begin('image'),incoming).kind,'applied');
      const result=created.instance.render();
      assert.equal(result.diagnostic.code,'resource-invalid');
      assert.equal(result.diagnostic.field,'image'); assert.equal(result.diagnostic.nodeId,'root');
      assert.match(result.diagnostic.cause,/resource/i);
    }
    created.instance.dispose();
  });
}

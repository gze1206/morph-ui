import test from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright-core';
import { launchTestBrowser } from './browser-test-support.mjs';

test('GH-46 AC-10 Canvas and Phaser replay inventory and replacement resources', { timeout: 60000 }, async t => {
  const files = new Map([
    ['/phaser.js', ['text/javascript', new URL('./node_modules/phaser/dist/phaser.min.js', import.meta.url)]],
    ['/runtimes/phaser/backend.mjs', ['text/javascript', new URL('../runtimes/phaser/backend.mjs', import.meta.url)]],
    ['/runtimes/canvas/backend.mjs', ['text/javascript', new URL('../runtimes/canvas/backend.mjs', import.meta.url)]],
    ['/runtimes/canvas/resources.mjs', ['text/javascript', new URL('../runtimes/canvas/resources.mjs', import.meta.url)]],
    ['/runtimes/canvas/capabilities.mjs', ['text/javascript', new URL('../runtimes/canvas/capabilities.mjs', import.meta.url)]],
    ['/runtimes/threejs/uil-loader.js', ['text/javascript', new URL('../runtimes/threejs/uil-loader.js', import.meta.url)]],
    ['/assets/frame.png', ['image/png', new URL('../games/assets/ui/panel-frame-small.png', import.meta.url)]],
    ['/assets/sword.png', ['image/png', new URL('../games/assets/items/sword.png', import.meta.url)]],
    ['/assets/button.png', ['image/png', new URL('../games/assets/ui/button.png', import.meta.url)]],
    ['/assets/health.png', ['image/png', new URL('../games/assets/ui/health-bar.png', import.meta.url)]],
  ]);
  const server = createServer(async (req, res) => {
    if (req.url === '/') { res.writeHead(200, { 'content-type': 'text/html' }); res.end('<link rel="icon" href="data:,"><canvas id="canvas" width="1280" height="720"></canvas><div id="game"></div>'); return; }
    const file = files.get(req.url);
    if (!file) { res.writeHead(404); res.end(); return; }
    try { res.writeHead(200, { 'content-type': file[0] }); res.end(await readFile(file[1])); } catch { res.destroy(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const browser = await launchTestBrowser(t, server, () => chromium.launch({ executablePath: process.env.MORPH_CHROMIUM_PATH || undefined }));
  const page = await browser.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(`http://127.0.0.1:${server.address().port}/`);
  await page.addScriptTag({ url: '/phaser.js' });
  const inventory = JSON.parse(await readFile(new URL('../tests/fixtures/inventory/24-6.json', import.meta.url), 'utf8'));
  const inventory100 = JSON.parse(await readFile(new URL('../tests/fixtures/inventory/100-10.json', import.meta.url), 'utf8'));
  const replacement = JSON.parse(await readFile(new URL('../tests/fixtures/uil-v1/replacement.json', import.meta.url), 'utf8'));
  const replay = JSON.parse(await readFile(new URL('../tests/fixtures/phase2/replay.json', import.meta.url), 'utf8'));
  const inventorySteps = replay.sequences.find(item => item.id === 'inventory-24-first-display').steps;
  const inventory100Steps = replay.sequences.find(item => item.id === 'inventory-100-first-display').steps;
  const replacementSteps = replay.sequences.find(item => item.id === 'document-replacement').steps;
  await page.evaluate(async doc => {
    const { createCanvasBackend } = await import('/runtimes/canvas/backend.mjs');
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const surface = document.createElement('canvas'); surface.width = 1280; surface.height = 720;
    window.phaserSurface = surface;
    const logs = [[], []]; window.textLogs = logs;
    const text = log => ({ host: {
      status: () => 'ready',
      measure(policy, value) { const c = surface.getContext('2d'); c.font = `${policy.fontSize}px sans-serif`; return { width: c.measureText(value).width, height: policy.fontSize }; },
      draw(policy, value, size, box, ctx, style) { log.push({ value, box: { ...box } }); ctx.font = `${policy.fontSize}px sans-serif`; ctx.textBaseline = 'top'; ctx.fillStyle = style.color; ctx.fillText(value, box.x, box.y, policy.wrapWidth); },
    }, fontId: 'sans-serif' });
    const canvas = createCanvasBackend(doc, { context: document.querySelector('#canvas').getContext('2d'), images: true, diagnosticSink() {}, text: text(logs[0]), required: [{ name: 'morph.resource', version: 1 }, { name: 'morph.text', version: 1 }] });
    if (!canvas.ok) throw new Error(JSON.stringify(canvas.diagnostic));
    window.canvasInstance = canvas.instance;
    window.game = new Phaser.Game({ type: Phaser.CANVAS, width: 1280, height: 720, transparent: true, parent: 'game', audio: { noAudio: true }, scene: { create() {
      try {
        const result = createPhaserBackend(doc, { scene: this, surface, textureKey: 'inventory-fixture', images: true, diagnosticSink() {}, text: text(logs[1]), required: [{ name: 'morph.resource', version: 1 }, { name: 'morph.text', version: 1 }] });
        if (!result.ok) { window.failure = JSON.stringify(result.diagnostic); return; }
        window.phaserInstance = result.instance; window.ready = true;
      } catch (error) { try { window.failure = String(error?.stack ?? error); } catch { window.failure = 'Unprintable error'; } }
    } } });
  }, inventory);
  await page.waitForFunction(() => window.ready || window.failure, null, { timeout: 15000 });
  assert.equal(await page.evaluate(() => window.failure), undefined);
  // GH-46 AC-6: replay shared ownership cases through public resource slots in Chromium.
  const resourceFixture = JSON.parse(await readFile(new URL('../tests/fixtures/backend-resource-lifecycle.json', import.meta.url), 'utf8'));
  const diagnosticFixture = JSON.parse(await readFile(new URL('../tests/fixtures/backend-diagnostics.json', import.meta.url), 'utf8'));
  assert.ok(resourceFixture.length >= 2); assert.ok(diagnosticFixture.length >= 11);
  const resourceChecks = await page.evaluate(async ({ scenarios, diagnostics }) => {
    const { createCanvasBackend } = await import('/runtimes/canvas/backend.mjs');
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const scene = window.game.scene.scenes[0];
    const doc = () => ({version:1,name:'resource',viewport:{width:10,height:10},root:{id:'root',kind:'panel',layout:{x:0,y:0,width:10,height:10},children:[]}});
    const checks = [];
    for (const kind of ['canvas','phaser']) for (const scenario of scenarios) {
      const surface=document.createElement('canvas'); surface.width=10; surface.height=10;
      const opts={required:[{name:'morph.resource',version:1}]};
      const made=kind === 'canvas' ? createCanvasBackend(doc(),{...opts,context:surface.getContext('2d')}) : createPhaserBackend(doc(),{...opts,scene,surface,textureKey:`contract-${scenario.id}`});
      if (!made.ok) throw new Error(JSON.stringify(made.diagnostic));
      const instance=made.instance, slot=instance.resourcesFor('slot'), tickets=new Map(), leases=new Map(), notifications=new Map(), steps=[];
      for (const step of scenario.steps) {
        if (step.lease && !leases.has(step.lease)) leases.set(step.lease,{releases:0,release(){this.releases++;}});
        if (step.op === 'begin') { const ticket=slot.begin(step.resource); tickets.set(step.ticket,ticket); notifications.set(step.ticket,0); ticket.onCancel(()=>notifications.set(step.ticket,notifications.get(step.ticket)+1)); }
        if (step.op === 'replace' && !instance.replace(doc()).ok) throw new Error('replacement failed');
        if (step.op === 'dispose') instance.dispose();
        let result;
        if (step.op === 'success') result=slot.completeSuccess(tickets.get(step.ticket),leases.get(step.lease));
        if (step.op === 'failure') result=slot.completeFailure(tickets.get(step.ticket),step.cause);
        if (step.op === 'cancel') result=slot.cancel();
        if (step.expected) steps.push({kind:result.kind,expected:step.expected,code:result.diagnostic?.code,expectedCode:step.code});
        if (step.releases !== undefined) steps.push({releases:leases.get(step.lease).releases,expectedReleases:step.releases});
        if (['replace','dispose','cancel'].includes(step.op)) steps.push({cancelled:tickets.get(step.ticket).signal.aborted,notifications:notifications.get(step.ticket)});
      }
      instance.dispose(); checks.push({kind,scenario:scenario.id,steps});
    }
    for (const kind of ['canvas','phaser']) {
      const surface=document.createElement('canvas'); surface.width=10; surface.height=10;
      const opts={required:[{name:'morph.resource',version:1}]};
      const made=kind === 'canvas' ? createCanvasBackend(doc(),{...opts,context:surface.getContext('2d')}) : createPhaserBackend(doc(),{...opts,scene,surface,textureKey:'fallback-contract'});
      const instance=made.instance, slot=instance.resourcesFor('slot'), other=instance.resourcesFor('other'), ticket=slot.begin('primary','fallback');
      let foreign=false; try { other.completeSuccess(ticket,{release(){}}); } catch (error) { foreign=error instanceof TypeError && /ticket/i.test(error.message); }
      const fallback=slot.completeFailure(ticket,'missing');
      const active={release(){throw new Error('release failure');}};
      slot.completeSuccess(slot.begin('active'),active);
      const pending=slot.begin('pending'); let callbacks=0;
      pending.onCancel(()=>{callbacks++; throw new Error('cancel failure');});
      let aggregate=false;
      try { instance.replace(doc()); } catch (error) { aggregate=error instanceof AggregateError && error.errors.some(item=>item?.message==='cancel failure') && error.errors.some(item=>item?.message==='release failure'); }
      checks.push({kind,scenario:'fallback',foreign,code:fallback.diagnostic?.code,aggregate,callbacks,aborted:pending.signal.aborted}); instance.dispose();
      const imageDoc=doc(); imageDoc.root.style={image:'missing'};
      const imageOptions={required:[{name:'morph.resource',version:1}],images:true};
      const imageBackend=kind === 'canvas' ? createCanvasBackend(imageDoc,{...imageOptions,context:surface.getContext('2d')}) : createPhaserBackend(imageDoc,{...imageOptions,scene,surface,textureKey:'missing-resource'});
      const imageSlot=imageBackend.instance.resourcesFor('root');
      imageSlot.completeSuccess(imageSlot.begin('missing'),{release(){}});
      const imageResult=imageBackend.instance.render();
      checks.push({kind,scenario:'missing-image',code:imageResult.diagnostic?.code,field:imageResult.diagnostic?.field,nodeId:imageResult.diagnostic?.nodeId});
      imageBackend.instance.dispose();
    }
    for (const kind of ['canvas','phaser']) for (const [index,item] of diagnostics.entries()) {
      const surface=document.createElement('canvas'); surface.width=10; surface.height=10;
      const documentValue=doc(); if (item.operation==='create') documentValue.version=item.documentVersion;
      const emitted=[]; let measured=0;
      const sink=item.sink==='none' ? undefined : diagnostic=>{
        emitted.push({...diagnostic});
        if (item.sink==='throw' || item.sink==='throw-first' || (item.sink==='throw-second' && emitted.length===2)) throw new Error('sink failed');
      };
      const host={status:id=>id===item.primaryId ? {status:'failed',cause:item.primaryCause} : 'ready',measure(){measured++;return {width:1,height:1};},draw(){}};
      const options={diagnosticSink:sink,required:[]};
      if (item.operation==='font-fallback') { options.text={host,fontId:item.primaryId}; options.required=[{name:'morph.text',version:1}]; }
      if (item.operation==='resource-fallback') options.required=[{name:'morph.resource',version:1}];
      const made=kind==='canvas' ? createCanvasBackend(documentValue,{...options,context:surface.getContext('2d')}) : createPhaserBackend(documentValue,{...options,scene,surface,textureKey:`diagnostic-${index}`});
      let result=made, started=0, retry=null, releases=0;
      if (item.operation==='font-fallback') result=made.instance.createTextSession(host,{fontId:item.primaryId,scale:1,wrapWidth:10},item.fallbackId).tryPrepare(item.text);
      if (item.operation==='resource-fallback') {
        const slot=made.instance.resourcesFor('fixture'), ticket=slot.begin(item.primaryId,item.fallbackId);
        if (item.stale) slot.begin('new');
        result=slot.completeFailure(ticket,item.primaryCause);
        if (result.kind==='retry') {
          if (!result.ticket) throw new Error('Fallback ticket is missing.');
          started++;
          const fallbackId=result.ticket.id, aborted=result.ticket.signal.aborted;
          const completion=slot.completeSuccess(result.ticket,{release(){releases++;}});
          retry={id:fallbackId,aborted,completion:completion.kind,currentId:slot.currentId};
        }
      }
      const code=result.ok===true ? 'ok' : ['retry','ignored'].includes(result.kind) ? result.kind : result.diagnostic?.code;
      if (made.ok) made.instance.dispose();
      checks.push({scenario:'diagnostic',kind,id:item.id,code,diagnostic:result.diagnostic ?? null,emitted,measured,started,retry,releases});
    }
    return checks;
  }, {scenarios:resourceFixture,diagnostics:diagnosticFixture});
  assert.equal(resourceChecks.filter(item => item.scenario === 'diagnostic').length, diagnosticFixture.length * 2, 'both backends must replay diagnostic fixture');
  for (const check of resourceChecks) {
    if (check.scenario === 'diagnostic') {
      const item=diagnosticFixture.find(value=>value.id===check.id);
      assert.equal(check.code,item.expectedCode,`${check.kind}: ${item.id}`);
      if (item.emittedCodes) {
        assert.deepEqual(check.emitted.map(value=>value.code),item.emittedCodes);
        for (const event of check.emitted) {
          assert.equal(event.severity,'warning');
          assert.equal(event.field,item.operation==='font-fallback' ? 'font' : 'resource');
          assert.equal(event.cause,event.code==='font-unavailable' ? item.primaryCause : item.fallbackId);
        }
      } else {
        assert.equal(check.emitted.length,item.emitted);
        for (const event of check.emitted) assert.deepEqual(event,{code:item.expectedCode,severity:'error',nodeId:null,field:item.field,cause:item.observedCause});
      }
      if (item.measured !== undefined) assert.equal(check.measured,item.measured);
      if (item.started !== undefined) {
        assert.equal(check.started,item.started);
        if (item.started) { assert.deepEqual(check.retry,{id:item.fallbackId,aborted:false,completion:'applied',currentId:item.fallbackId}); assert.equal(check.releases,1); }
        else assert.equal(check.retry,null);
      }
      if (check.diagnostic) {
        assert.equal(check.diagnostic.severity,'error');
        assert.equal(check.diagnostic.field,item.field ?? (item.operation==='font-fallback' ? 'font' : 'resource'));
        if (item.cause) assert.ok(check.diagnostic.cause.includes(item.cause));
        if (item.observedCause) assert.ok(check.diagnostic.cause.includes(item.observedCause));
        if (['diagnostic-required','diagnostic-sink-failed'].includes(item.expectedCode)) {
          assert.ok(check.diagnostic.cause.includes(item.primaryCause)); assert.ok(check.diagnostic.cause.includes(item.fallbackId));
        }
        if (item.expectedCode==='diagnostic-sink-failed') assert.ok(check.diagnostic.cause.includes('sink failed'));
      }
      continue;
    }
    if (check.scenario === 'missing-image') { assert.equal(check.code,'resource-invalid'); assert.equal(check.field,'image'); assert.equal(check.nodeId,'root'); continue; }
    if (check.scenario === 'fallback') { assert.equal(check.foreign,true); assert.equal(check.code,'diagnostic-required'); assert.equal(check.aggregate,true); assert.equal(check.callbacks,1); assert.equal(check.aborted,true); continue; }
    for (const step of check.steps) {
      if (step.expected) assert.equal(step.kind.toLowerCase(),step.expected.toLowerCase(),`${check.kind}: ${check.scenario}`);
      if (step.expectedCode) assert.equal(step.code,step.expectedCode);
      if (step.expectedReleases !== undefined) assert.equal(step.releases,step.expectedReleases);
      if (step.cancelled !== undefined) { assert.equal(step.cancelled,true); assert.equal(step.notifications,1); }
    }
  }
  // GH-46 AC-10: execute every step of the shared 100-slot sequence with actual assets.
  const observed100 = await page.evaluate(async ({ documentValue, steps }) => {
    const { createCanvasBackend } = await import('/runtimes/canvas/backend.mjs');
    const { createPhaserBackend } = await import('/runtimes/phaser/backend.mjs');
    const scene=window.game.scene.scenes[0];
    window.phaserInstance.display.setVisible(false);
    const canvas=document.createElement('canvas'); canvas.width=1280; canvas.height=720;
    const surface=document.createElement('canvas'); surface.width=1280; surface.height=720;
    const logs=[[],[]];
    const text = index => ({fontId:'sans-serif',host:{
      status:()=> 'ready',
      measure(policy,value){const ctx=surface.getContext('2d');ctx.font=`${policy.fontSize}px sans-serif`;return {width:ctx.measureText(value).width,height:policy.fontSize};},
      draw(policy,value,size,box,ctx,style){logs[index].push(value);ctx.font=`${policy.fontSize}px sans-serif`;ctx.textBaseline='top';ctx.fillStyle=style.color;ctx.fillText(value,box.x,box.y,policy.wrapWidth);},
    }});
    const base={images:true,diagnosticSink(){},required:[{name:'morph.resource',version:1},{name:'morph.text',version:1}]};
    const first=createCanvasBackend(documentValue,{...base,context:canvas.getContext('2d'),text:text(0)});
    const second=createPhaserBackend(documentValue,{...base,scene,surface,textureKey:'inventory-100-fixture',text:text(1)});
    if (!first.ok || !second.ok) throw new Error(JSON.stringify([first.diagnostic,second.diagnostic]));
    const instances=[first.instance,second.instance], released=[0,0];
    const frame=new Image(); frame.src='/assets/frame.png'; await frame.decode();
    const frameId='inventory/i0/npopup', iconId='inventory/i0/npopup/ngrid-viewport/nslots/nslot-0/nicon';
    for (let i=0;i<instances.length;i++) {
      const slot=instances[i].resourcesFor(frameId);
      if (slot.completeSuccess(slot.begin(documentValue.root.children[0].style.image),{resource:frame,release(){released[i]++;}}).kind !== 'applied') throw new Error('Frame lease failed.');
    }
    for (const instance of instances) for (const [key,value] of Object.entries(steps[0].patch)) instance.setState(key,String(value));
    const missing=steps[0].patch.slotIcon0, response=await fetch(`/assets/${encodeURIComponent(missing)}`);
    const fallback=[];
    for (let i=0;i<instances.length;i++) {
      const slot=instances[i].resourcesFor(iconId);
      const result=slot.completeFailure(slot.begin(missing,'transparent'),`HTTP ${response.status}`);
      if (result.kind !== 'retry') throw new Error(JSON.stringify(result));
      const transparent=document.createElement('canvas'); transparent.width=1; transparent.height=1;
      const applied=slot.completeSuccess(result.ticket,{resource:transparent,release(){released[i]++;}});
      fallback.push({kind:result.kind,applied:applied.kind,id:slot.currentId,request:slot.currentRequestId,alpha:transparent.getContext('2d').getImageData(0,0,1,1).data[3]});
    }
    for (const instance of instances) { const result=instance.render(); if(!result.ok) throw new Error(JSON.stringify(result)); }
    await new Promise(resolve=>window.game.events.once('postrender',resolve));
    const points=[[500,400],[415,292],[415,656],[100,100]];
    const pixels=[canvas,window.game.canvas,surface].map(target=>points.map(([x,y])=>[...target.getContext('2d').getImageData(x,y,1,1).data]));
    const events=steps.slice(1).map(step=>instances.map(instance=>instance.clickAt(...step.point)));
    const stateValues=instances.map(instance=>({sortLabel:instance.getState('sortLabel'),slotIcon0:instance.getState('slotIcon0')}));
    for (let i=0;i<instances.length;i++) {
      const red=document.createElement('canvas'); red.width=1; red.height=1;
      const redContext=red.getContext('2d'); redContext.fillStyle='#ff0000'; redContext.fillRect(0,0,1,1);
      const slot=instances[i].resourcesFor(iconId);
      if (slot.completeSuccess(slot.begin(missing),{resource:red,release(){released[i]++;}}).kind!=='applied') throw new Error('Control lease failed.');
    }
    for (const instance of instances) { const result=instance.render(); if(!result.ok) throw new Error(JSON.stringify(result)); }
    await new Promise(resolve=>window.game.events.once('postrender',resolve));
    const controlPixels=[canvas,window.game.canvas].map(target=>[...target.getContext('2d').getImageData(415,292,1,1).data]);
    const labels=logs.map(log=>log.filter(value=>value===steps[0].expect.bindings[0].value));
    const slots=documentValue.root.children[0].children.find(node=>node.id.endsWith('/ngrid-viewport')).children.find(node=>node.id.endsWith('/nslots')).children.length;
    instances.forEach(instance=>instance.dispose());
    window.phaserInstance.display.setVisible(true);
    return {events,pixels,labels,fallback,status:response.status,released,slots,stateValues,controlPixels};
  }, {documentValue:inventory100,steps:inventory100Steps});
  assert.equal(observed100.slots,100);
  assert.equal(observed100.status,404);
  assert.deepEqual(observed100.fallback,[0,1].map(()=>({kind:'retry',applied:'applied',id:'transparent',request:inventory100Steps[0].patch.slotIcon0,alpha:0})));
  assert.equal(inventory100Steps[0].expect.bindings.find(binding=>binding.field==='image').value,null);
  assert.ok(observed100.labels.every(labels=>labels.length>0));
  assert.deepEqual(observed100.labels[0],observed100.labels[1]);
  assert.deepEqual(observed100.released,[3,3]);
  assert.deepEqual(observed100.stateValues,[0,1].map(()=>({sortLabel:inventory100Steps[0].patch.sortLabel,slotIcon0:inventory100Steps[0].patch.slotIcon0})));
  assert.deepEqual(observed100.controlPixels,[[255,0,0,255],[255,0,0,255]],'nontransparent control image reaches both outputs');
  assert.ok(observed100.pixels[0][0][3]>0);
  assert.deepEqual(observed100.pixels[0][1],[32,41,52,255], 'transparent fallback exposes the slot background');
  assert.deepEqual(observed100.pixels[1][1],[32,41,52,255], 'Phaser displays the slot background under transparent fallback');
  for (let i=0;i<observed100.pixels[0].length;i++) for (let channel=0;channel<4;channel++) assert.ok(Math.abs(observed100.pixels[0][i][channel]-observed100.pixels[1][i][channel])<=2,`inventory-100 pixel ${i}, channel ${channel}`);
  const observed = await page.evaluate(async ({ inventory, inventorySteps, replacement, replacementSteps }) => {
    const instances = [window.canvasInstance, window.phaserInstance];
    const imageFiles = { '../games/assets/ui/panel-frame-small.png': '/assets/frame.png', '../games/assets/items/sword.png': '/assets/sword.png', 'ui/button.png': '/assets/button.png', 'ui/health-bar.png': '/assets/health.png' };
    const images = {};
    for (const [key, url] of Object.entries(imageFiles)) { const image = new Image(); image.src = url; await image.decode(); images[key] = image; }
    const counts = [0, 0];
    async function lease(index, id) {
      const bitmap = await createImageBitmap(images[id]);
      let released = false;
      return { resource: bitmap, release() { if (released) throw new Error('Duplicate release'); released = true; counts[index]++; bitmap.close(); } };
    }
    async function install(index, nodeId, id) {
      const slot = instances[index].resourcesFor(nodeId);
      const result = slot.complete(slot.begin(id), { kind: 'success', lease: await lease(index, id) });
      if (result.kind !== 'applied') throw new Error(JSON.stringify(result));
    }
    const frameId = 'inventory/i0/npopup';
    const iconId = 'inventory/i0/npopup/ngrid-viewport/nslots/nslot-0/nicon';
    const frameImage = inventory.root.children[0].style.image;
    for (let i = 0; i < instances.length; i++) await install(i, frameId, frameImage);
    const state = patch => instances.forEach(instance => Object.entries(patch).forEach(([key, value]) => instance.setState(key, String(value))));
    async function render(rect = [499, 367, 32, 32]) {
      window.textLogs.forEach(log => { log.length = 0; });
      instances.forEach(instance => { const result = instance.render(); if (!result.ok) throw new Error(JSON.stringify(result.diagnostic)); });
      await new Promise(resolve => window.game.events.once('postrender', resolve));
      const canvases = [document.querySelector('#canvas'), window.game.canvas, window.phaserSurface];
      const pixels = canvases.map(canvas => canvas.getContext('2d').getImageData(...rect).data);
      let maxDelta = 0, detail = null;
      for (let n = 0; n < pixels[0].length; n += 4) {
        const a = pixels[0][n + 3], b = pixels[1][n + 3];
        maxDelta = Math.max(maxDelta, Math.abs(a - b));
        for (let c = 0; c < 3; c++) { const delta = Math.abs(pixels[0][n + c] * a / 255 - pixels[1][n + c] * b / 255); if (delta > maxDelta) { maxDelta = delta; detail = [n / 4, [...pixels[0].slice(n, n + 4)], [...pixels[1].slice(n, n + 4)]]; } }
      }
      return { pixels: [...pixels[0]], maxDelta, detail, inner: detail ? [...pixels[2].slice(detail[0] * 4, detail[0] * 4 + 4)] : null, texts: window.textLogs.map(log => [...log]) };
    }
    state(inventorySteps[0].patch);
    const sword = inventorySteps[0].patch.slotIcon0;
    for (let i = 0; i < instances.length; i++) await install(i, iconId, sword);
    const withSword = await render();
    const inventoryEvents = instances.map(instance => instance.clickAt(...inventorySteps[1].point));
    state(inventorySteps[2].patch);
    const withoutSword = await render();
    const retainedIds = instances.map(instance => instance.resourcesFor(iconId).currentId);
    const unboundValues = instances.map(instance => instance.getState('slotIcon0'));

    const oldSlots = instances.map(instance => instance.resourcesFor(iconId));
    const replacedTickets = oldSlots.map(slot => slot.begin(sword));
    const firstReplacement = instances.map(instance => instance.replace(replacement.before));
    const afterFirstReplacement = [...counts];
    const replacedLate = [];
    for (let i = 0; i < instances.length; i++) replacedLate.push(oldSlots[i].complete(replacedTickets[i], { kind: 'success', lease: await lease(i, sword) }));
    for (let i = 0; i < instances.length; i++) await install(i, 'art', 'ui/button.png');
    const oldEvent = instances.map(instance => instance.clickAt(...replacementSteps[0].point));
    state(replacementSteps[1].patch);
    const oldSeven = await render([61, 47, 30, 24]);
    state(replacementSteps[2].patch);
    const oldFrame = await render([61, 47, 30, 24]);
    const rejectedHover = instances.map(instance => instance.replace(replacement.after));
    const preserved = instances.map(instance => ({ name: instance.document.name, gold: instance.getState('gold') }));
    // The host explicitly removes the unsupported hover event before retrying.
    const supportedAfter = structuredClone(replacement.after);
    delete supportedAfter.root.children.find(node => node.id === 'missing').events;
    const accepted = instances.map(instance => instance.replace(supportedAfter));
    const afterSecondReplacement = [...counts];
    const hiddenState = instances.map(instance => instance.getState('open'));
    const hiddenEvent = instances.map(instance => instance.clickAt(...replacementSteps[4].point));
    const invalid = instances.map(instance => instance.replace(replacement.invalid));
    const afterInvalid = instances.map(instance => ({ name: instance.document.name, gold: instance.getState('gold'), image: instance.resourcesFor('art').currentId }));
    state(replacementSteps[6].patch);
    const missing = replacement.expected.missingArt;
    const fallbackId = replacement.expected.fallbackArt;
    const missingResponse = await fetch(`/assets/${encodeURIComponent(missing)}`);
    if (missingResponse.ok) throw new Error('Expected missing asset.');
    const missingStatus = missingResponse.status;
    const failedLoad = { kind: 'failure', cause: `HTTP ${missingResponse.status}` };
    const fallback = [];
    for (let i = 0; i < instances.length; i++) {
      await install(i, 'art', fallbackId);
      const art = instances[i].resourcesFor('art');
      const failed = art.complete(art.begin(missing, { fallbackId }), failedLoad);
      if (failed.kind !== 'retry') throw new Error(JSON.stringify(failed));
      const applied = art.complete(failed.ticket, { kind: 'success', lease: await lease(i, fallbackId) });
      fallback.push({ failed: failed.kind, applied: applied.kind, id: art.currentId, request: art.currentRequestId });
      const blank = document.createElement('canvas'); blank.width = 1; blank.height = 1;
      const absent = instances[i].resourcesFor('missing');
      const absentFailed = absent.complete(absent.begin(missing, { fallbackId: 'transparent' }), failedLoad);
      let blankReleased = false;
      const blankLease = { resource: blank, release() { if (blankReleased) throw new Error('Duplicate release'); blankReleased = true; counts[i]++; } };
      if (absentFailed.kind !== 'retry' || absent.complete(absentFailed.ticket, { kind: 'success', lease: blankLease }).kind !== 'applied') throw new Error('Missing image fallback failed.');
    }
    const afterFallback = [...counts];
    const afterFrame = await render([16, 48, 30, 24]);
    const newEvent = instances.map(instance => instance.clickAt(...replacementSteps[7].point));
    const edgeEvent = instances.map(instance => instance.clickAt(...replacementSteps[8].point));
    state(replacementSteps[9].patch);
    for (let i = 0; i < instances.length; i++) await install(i, 'art', replacementSteps[9].patch.art);
    const finalImage = instances.map(instance => instance.resourcesFor('art').currentId);
    const finalFrame = await render([16, 48, 30, 24]);
    const lateSlots = instances.map(instance => instance.resourcesFor('art'));
    const late = lateSlots.map(slot => slot.begin('ui/button.png'));
    const disposed = instances.map(instance => instance.dispose() === undefined);
    const beforeLate = [...counts];
    const lateResults = [];
    for (let i = 0; i < instances.length; i++) lateResults.push(lateSlots[i].complete(late[i], { kind: 'success', lease: await lease(i, 'ui/button.png') }));
    window.game.destroy(true);
    return { withSword, withoutSword, inventoryEvents, retainedIds, unboundValues, firstReplacement, afterFirstReplacement, replacedAborted: replacedTickets.map(ticket => ticket.signal.aborted), replacedLate, oldEvent, oldSeven, oldFrame, rejectedHover, preserved, accepted, afterSecondReplacement, hiddenState, hiddenEvent, missingStatus, fallback, afterFallback, afterFrame, newEvent, edgeEvent, invalid, afterInvalid, finalImage, finalFrame, lateAborted: late.map(ticket => ticket.signal.aborted), disposed, beforeLate, counts, lateResults };
  }, { inventory, inventorySteps, replacement, replacementSteps });
  assert.deepEqual(errors, []);
  assert.deepEqual(observed100.events, inventory100Steps.slice(1).map(step => [step.expect.events[0] ?? null, step.expect.events[0] ?? null]));
  assert.ok(observed.withSword.maxDelta <= 2);
  assert.ok(observed.withoutSword.maxDelta <= 2);
  assert.notDeepEqual(observed.withSword.pixels, observed.withoutSword.pixels);
  assert.ok(observed.withSword.texts[0].some(item => item.value === 'Name'));
  assert.deepEqual(observed.withSword.texts[0], observed.withSword.texts[1]);
  assert.deepEqual(observed.inventoryEvents, [inventorySteps[1].expect.events[0], inventorySteps[1].expect.events[0]]);
  assert.deepEqual(observed.retainedIds, [inventorySteps[0].patch.slotIcon0, inventorySteps[0].patch.slotIcon0]);
  assert.deepEqual(observed.unboundValues, [inventorySteps[2].patch.slotIcon0, inventorySteps[2].patch.slotIcon0]);
  assert.equal(inventorySteps[2].expect.bindings.find(binding => binding.id.endsWith('/nicon')).value, null);
  for (const result of observed.firstReplacement) assert.equal(result.ok, true);
  assert.deepEqual(observed.afterFirstReplacement, [2, 2]);
  assert.deepEqual(observed.replacedAborted, [true, true]);
  assert.deepEqual(observed.replacedLate, [{ kind: 'ignored' }, { kind: 'ignored' }]);
  assert.deepEqual(observed.oldEvent, [replacementSteps[0].expect.events[0], replacementSteps[0].expect.events[0]]);
  assert.ok(observed.oldSeven.texts[0].some(item => item.value === replacementSteps[1].expect.bindings[0].value));
  assert.deepEqual(observed.oldSeven.texts[0], observed.oldSeven.texts[1]);
  assert.ok(observed.oldFrame.texts[0].some(item => item.value === 'Old 11'));
  assert.deepEqual(observed.oldFrame.texts[0], observed.oldFrame.texts[1]);
  assert.ok(observed.oldFrame.pixels.some((value, index) => index % 4 === 3 && value > 0));
  assert.ok(observed.oldFrame.maxDelta <= 2, `old frame delta ${observed.oldFrame.maxDelta} ${JSON.stringify(observed.oldFrame.detail)} inner=${JSON.stringify(observed.oldFrame.inner)}`);
  for (const result of observed.rejectedHover) { assert.equal(result.diagnostic.code, 'unsupported-feature'); assert.equal(result.diagnostic.nodeId, 'missing'); assert.equal(result.diagnostic.field, 'events'); }
  assert.deepEqual(observed.preserved, [{ name: replacement.before.name, gold: '11' }, { name: replacement.before.name, gold: '11' }]);
  for (const result of observed.accepted) assert.equal(result.ok, true);
  assert.deepEqual(observed.afterSecondReplacement, [4, 4]);
  assert.deepEqual(observed.hiddenState, [String(replacementSteps[3].expect.bindings.find(binding => binding.field === 'visible').value), String(replacementSteps[3].expect.bindings.find(binding => binding.field === 'visible').value)]);
  assert.deepEqual(observed.hiddenEvent, [replacementSteps[4].expect.events[0] ?? null, replacementSteps[4].expect.events[0] ?? null]);
  assert.equal(observed.missingStatus, 404);
  for (const result of observed.fallback) assert.deepEqual(result, { failed: 'retry', applied: 'applied', id: replacement.expected.fallbackArt, request: replacement.expected.missingArt });
  assert.deepEqual(observed.afterFallback, [5, 5]);
  assert.ok(observed.afterFrame.texts[0].some(item => item.value === 'New 11'));
  assert.deepEqual(observed.afterFrame.texts[0], observed.afterFrame.texts[1]);
  assert.ok(observed.afterFrame.maxDelta <= 2, `fallback frame delta ${observed.afterFrame.maxDelta}`);
  assert.deepEqual(observed.newEvent, [replacementSteps[7].expect.events[0], replacementSteps[7].expect.events[0]]);
  assert.deepEqual(observed.edgeEvent, [null, null]);
  for (const result of observed.invalid) assert.equal(result.ok, false);
  assert.deepEqual(observed.afterInvalid, [{ name: replacement.after.name, gold: '11', image: null }, { name: replacement.after.name, gold: '11', image: null }]);
  assert.deepEqual(observed.finalImage, [replacementSteps[9].patch.art, replacementSteps[9].patch.art]);
  assert.deepEqual(observed.finalFrame.texts[0], observed.finalFrame.texts[1]);
  assert.ok(observed.finalFrame.maxDelta <= 2, `final frame delta ${observed.finalFrame.maxDelta}`);
  assert.notDeepEqual(observed.afterFrame.pixels, observed.finalFrame.pixels);
  assert.deepEqual(observed.lateAborted, [true, true]);
  assert.deepEqual(observed.disposed, [true, true]);
  assert.deepEqual(observed.lateResults, [{ kind: 'ignored' }, { kind: 'ignored' }]);
  assert.deepEqual(observed.counts, observed.beforeLate.map(value => value + 1));
  assert.deepEqual(observed.counts, [9, 9]);
});

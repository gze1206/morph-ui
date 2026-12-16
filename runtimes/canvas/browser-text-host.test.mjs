import test from 'node:test';
import assert from 'node:assert/strict';

test('GH-157 AC-1 browser text host uses font readiness and consistent width', async () => {
  const { createBrowserTextHost } = await import('./browser-text-host.mjs');
  const calls = [];
  const context = { measureText(text) { return { width: text.length * 4 }; }, fillText(...args) { calls.push(args); } };
  const fonts = { check(font) { calls.push(font); return true; }, load() { return Promise.resolve([]); } };
  const host = createBrowserTextHost(context, fonts);
  await host.prepare('sans-serif', 'hello', {fontSize:10, scale:1});
  assert.equal(host.status('sans-serif', 'hello', {fontSize:10, scale:1}), 'ready');
  const policy = { fontId: 'sans-serif', fontSize: 10, scale: 1, wrapWidth: 12 };
  const size = host.measure(policy, 'hello');
  assert.equal(size.width, 12);
  host.draw(policy, 'hello', size, { x: 2, y: 3, width: 12, height: 10 }, context, { color: '#fff', textAlign: 'left', verticalAlign: 'top' });
  assert.ok(calls.some(call => Array.isArray(call) && call[0] === 'hello'));
});

test('GH-157 AC-1 font loading uses actual text and waits for unicode-range readiness', async () => {
  const { createBrowserTextHost } = await import('./browser-text-host.mjs');
  let resolveLoad, loaded = false;
  const calls = [];
  const fonts = {
    check(font, text) { calls.push(['check', font, text]); return loaded; },
    load(font, text) { calls.push(['load', font, text]); return new Promise(resolve => { resolveLoad = () => { loaded = true; resolve([]); }; }); },
  };
  const host = createBrowserTextHost({ measureText() {} }, fonts);
  const policy = { fontSize: 12, scale: 2 };
  assert.equal(host.status('WebFont', '한글', policy), 'pending');
  assert.deepEqual(calls.slice(0, 2), [['check', '24px WebFont', '한글'], ['load', '24px WebFont', '한글']]);
  assert.equal(host.status('WebFont', '한글', policy), 'pending');
  assert.equal(calls.filter(call => call[0] === 'load').length, 1);
  resolveLoad(); await Promise.resolve();
  assert.equal(host.status('WebFont', '한글', policy), 'ready');
  assert.deepEqual(calls.at(-1), ['check', '24px WebFont', '한글']);
});

test('GH-157 AC-1 readiness checks text after loading and reports failed loads', async () => {
  const { createBrowserTextHost } = await import('./browser-text-host.mjs');
  let available = false;
  const calls = [];
  const fonts = {
    load(font, text) { calls.push(['load', font, text]); return text === '실패' ? Promise.reject(new Error('font unavailable')) : Promise.resolve([]); },
    check(font, text) { calls.push(['check', font, text]); return available; },
  };
  const host = createBrowserTextHost({measureText() {}}, fonts);
  await host.prepare('Korean', '한글', {fontSize:14,scale:1});
  assert.equal(host.status('Korean', '한글', {fontSize:14,scale:1}), 'pending');
  available = true;
  assert.equal(host.status('Korean', '한글', {fontSize:14,scale:1}), 'ready');
  assert.deepEqual(calls.at(-1), ['check', '14px Korean', '한글']);
  await host.prepare('Korean', '실패', {fontSize:14,scale:1});
  assert.match(host.status('Korean', '실패', {fontSize:14,scale:1}).cause, /font unavailable/);
});

test('GH-157 AC-1 more than 128 distinct text nodes eventually render', async () => {
  const {createCanvasBackend} = await import('./backend.mjs');
  const {createBrowserTextHost} = await import('./browser-text-host.mjs');
  const drawn = [];
  const context = {save(){},restore(){},clearRect(){},beginPath(){},rect(){},clip(){},fillRect(){},measureText(t){return {width:t.length};},fillText(t){drawn.push(t);}};
  const loaded = new Set();
  const fonts = {load(font, text){loaded.add(`${font}:${text}`); return Promise.resolve([]);},check(font, text){return loaded.has(`${font}:${text}`);}};
  const nodes = Array.from({length: 160}, (_, i) => ({id:`label-${i}`,kind:'label',text:`text-${i}`,style:{fontSize:i+1},layout:{x:0,y:0,width:100,height:20},children:[]}));
  const doc = {version:1,name:'many',viewport:{width:100,height:20},root:{id:'root',kind:'panel',layout:{x:0,y:0,width:100,height:20},children:nodes}};
  const created = createCanvasBackend(doc,{context,text:{host:createBrowserTextHost(context,fonts),fontId:'sans-serif'}});
  assert.equal(created.ok, true);
  let result;
  for (let frame=0; frame<170; frame++) {
    result = created.instance.render();
    if (result.ok) break;
    assert.equal(result.diagnostic.code, 'font-pending');
    await Promise.resolve();
  }
  assert.equal(result.ok, true, 'all font requests must make progress');
  assert.equal(drawn.length, 160);
  assert.equal(created.instance.render().ok, true);
  assert.equal(drawn.length, 320);
  created.instance.dispose();
});

test('GH-157 AC-1 dynamic text keeps completed font cache bounded and supports clear', async () => {
  const {createCanvasBackend} = await import('./backend.mjs');
  const {createBrowserTextHost} = await import('./browser-text-host.mjs');
  const loaded = new Set();
  const fonts = {check(_font, text) { return loaded.has(text); }, load(_font, text) { loaded.add(text); return Promise.resolve([]); }};
  let drawn = 0;
  const context = {save(){},restore(){},clearRect(){},beginPath(){},rect(){},clip(){},fillRect(){},measureText(){return {width:1};},fillText(){drawn++;}};
  const host = createBrowserTextHost(context, fonts);
  const doc = {version:1,name:'scores',viewport:{width:100,height:20},root:{id:'root',kind:'panel',layout:{x:0,y:0,width:100,height:20},children:[{id:'score',kind:'label',text:'',bind:{text:'score-{score}'},layout:{x:0,y:0,width:100,height:20},children:[]}]}};
  const created = createCanvasBackend(doc,{context,text:{host,fontId:'font'}});
  assert.equal(created.ok, true);
  for (let i = 0; i < 1200; i++) {
    created.instance.setState('score', String(i));
    assert.equal(created.instance.render().diagnostic?.code, 'font-pending');
    await Promise.resolve();
    assert.equal(created.instance.render().ok, true);
    assert.ok(host.cacheSize <= 128, `cache grew to ${host.cacheSize}`);
  }
  assert.equal(drawn, 1200);
  host.clear();
  assert.equal(host.cacheSize, 0);
  created.instance.dispose();
});

test('GH-157 AC-1 clear forgets in-flight requests without restoring them later', async () => {
  const {createBrowserTextHost} = await import('./browser-text-host.mjs');
  let finish;
  const fonts = {check(){return false;},load(){return new Promise(resolve => {finish=resolve;});}};
  const host = createBrowserTextHost({measureText(){}}, fonts);
  assert.equal(host.status('WebFont', '한글', {fontSize:12,scale:1}), 'pending');
  assert.equal(host.cacheSize, 1);
  host.clear();
  assert.equal(host.cacheSize, 0);
  finish([]); await Promise.resolve();
  assert.equal(host.cacheSize, 0);
});

test('GH-157 AC-1 pending font requests are protected and completed entries are bounded', async () => {
  const {createBrowserTextHost} = await import('./browser-text-host.mjs');
  const finish = [];
  const fonts = {check(){return false;},load(){return new Promise(resolve => finish.push(resolve));}};
  const host = createBrowserTextHost({measureText(){}}, fonts);
  const requests = Array.from({length:160}, (_, i) => host.prepare('font', `text-${i}`, {fontSize:12,scale:1}));
  assert.equal(host.cacheSize, 160);
  for (const resolve of finish) resolve([]);
  await Promise.all(requests);
  assert.equal(host.cacheSize, 128);
  host.clear();
  assert.equal(host.cacheSize, 0);
});

test('GH-157 AC-1 failed primary font fallback renders over 128 distinct texts repeatedly', async () => {
  const {createCanvasBackend} = await import('./backend.mjs');
  const {createBrowserTextHost} = await import('./browser-text-host.mjs');
  const failures = new Map();
  const fonts = {
    check(font) { return font.endsWith('fallback'); },
    load(font, text) {
      if (font.endsWith('primary')) {
        failures.set(text, (failures.get(text) ?? 0) + 1);
        return Promise.reject(new Error('primary unavailable'));
      }
      return Promise.resolve([]);
    },
  };
  let drawn = 0;
  const context = {save(){},restore(){},clearRect(){},beginPath(){},rect(){},clip(){},fillRect(){},measureText(){return {width:1};},fillText(){drawn++;}};
  const host = createBrowserTextHost(context, fonts);
  const nodes = Array.from({length:160}, (_, i) => ({id:`fallback-${i}`,kind:'label',text:`text-${i}`,layout:{x:0,y:0,width:100,height:20},children:[]}));
  const doc = {version:1,name:'fallbacks',viewport:{width:100,height:20},root:{id:'root',kind:'panel',layout:{x:0,y:0,width:100,height:20},children:nodes}};
  const created = createCanvasBackend(doc,{context,diagnosticSink(){},text:{host,fontId:'primary',fallbackFontId:'fallback'}});
  assert.equal(created.ok, true);
  let result;
  for (let frame=0; frame<350; frame++) {
    result = created.instance.render();
    if (result.ok) break;
    assert.equal(result.diagnostic.code, 'font-pending');
    await Promise.resolve();
  }
  assert.equal(result.ok, true, 'all fallback text must eventually render');
  assert.equal(drawn, 160);
  assert.equal(created.instance.render().ok, true, 'the next unchanged frame must render');
  assert.equal(drawn, 320);
  assert.ok([...failures.values()].every(count => count === 1));
  assert.ok(host.cacheSize > 128, 'visible requests remain protected');
  assert.equal(created.instance.replace({...doc, root:{...doc.root, children:[nodes[0]]}}).ok, true);
  assert.equal(created.instance.render().ok, true);
  assert.ok(host.cacheSize <= 128, 'unreferenced requests are evicted');
  created.instance.dispose();
  assert.ok(host.cacheSize > 0, 'disposing an instance does not clear the borrowed host');
  host.clear();
  assert.equal(host.cacheSize, 0);
});

test('GH-157 AC-1 shared text host preserves visible fallback requests for both instances', async () => {
  const {createCanvasBackend} = await import('./backend.mjs');
  const {createBrowserTextHost} = await import('./browser-text-host.mjs');
  const counts = new Map();
  const fonts = {check(font){return font.endsWith('fallback');},load(font,text){counts.set(text,(counts.get(text)??0)+1);return Promise.reject(new Error('unavailable'));}};
  const context = {save(){},restore(){},clearRect(){},beginPath(){},rect(){},clip(){},fillRect(){},measureText(){return {width:1};},fillText(){}};
  const host = createBrowserTextHost(context,fonts);
  const make = prefix => {
    const children=Array.from({length:160},(_,i)=>({id:`${prefix}-${i}`,kind:'label',text:`${prefix}-${i}`,layout:{x:0,y:0,width:100,height:20},children:[]}));
    const doc={version:1,name:prefix,viewport:{width:100,height:20},root:{id:'root',kind:'panel',layout:{x:0,y:0,width:100,height:20},children}};
    return createCanvasBackend(doc,{context,diagnosticSink(){},text:{host,fontId:'primary',fallbackFontId:'fallback'}}).instance;
  };
  const first=make('first'), second=make('second');
  let a,b;
  for(let i=0;i<350;i++) {
    a=first.render(); b=second.render();
    if(a.ok && b.ok) break;
    await Promise.resolve();
  }
  assert.equal(a.ok && b.ok, true, 'both shared instances must progress');
  assert.equal(first.render().ok, true);
  assert.equal(second.render().ok, true);
  assert.ok([...counts.values()].every(count => count === 1));
  assert.ok(host.cacheSize >= 320);
  first.dispose();
  assert.equal(second.render().ok, true, 'disposing one instance must not unpin the other');
  assert.ok(host.cacheSize >= 160);
  second.dispose();
  assert.ok(host.cacheSize <= 128, 'disposing both instances releases their frame protection');
  host.clear();
});

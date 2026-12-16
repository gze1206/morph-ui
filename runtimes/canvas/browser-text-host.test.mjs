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
  assert.deepEqual(calls[0], ['load', '24px WebFont', '한글']);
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

import test from 'node:test';
import assert from 'node:assert/strict';

test('GH-157 AC-1 browser text host uses font readiness and consistent width', async () => {
  const { createBrowserTextHost } = await import('./browser-text-host.mjs');
  const calls = [];
  const context = { measureText(text) { return { width: text.length * 4 }; }, fillText(...args) { calls.push(args); } };
  const fonts = { check(font) { calls.push(font); return true; } };
  const host = createBrowserTextHost(context, fonts);
  assert.equal(host.status('sans-serif'), 'ready');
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

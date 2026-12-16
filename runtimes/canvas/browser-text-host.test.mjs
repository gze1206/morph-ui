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

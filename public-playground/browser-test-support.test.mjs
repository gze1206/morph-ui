import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { connect } from 'node:net';
import { launchTestBrowser } from './browser-test-support.mjs';

function harness() {
  const callbacks = [];
  return { t: { after: callback => callbacks.push(callback) }, async finish() { for (const callback of callbacks) await callback(); } };
}
test('GH-46 AC-10 browser cleanup closes browser before active server connection', async () => {
  const server = createServer();
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const socket = connect(server.address().port, '127.0.0.1');
  await new Promise(resolve => socket.once('connect', resolve));
  const h = harness();
  const events = [];
  const originalCloseAll = server.closeAllConnections.bind(server);
  server.closeAllConnections = () => { events.push('connections'); originalCloseAll(); };
  const browser = { async close() { events.push('browser'); socket.destroy(); } };
  let timer;
  try {
    assert.equal(await launchTestBrowser(h.t, server, async () => browser), browser);
    const timeout = new Promise((_, reject) => { timer = setTimeout(() => reject(new Error('cleanup blocked by active connection')), 3000); timer.unref(); });
    await Promise.race([h.finish(), timeout]);
    assert.deepEqual(events, ['browser', 'connections']);
    assert.equal(server.listening, false);
  } finally { clearTimeout(timer); socket.destroy(); server.closeAllConnections(); server.close(); }
});
test('GH-46 AC-10 browser cleanup closes server when launch fails', async () => {
  const events = [];
  const h = harness();
  const server = { closeAllConnections() { events.push('connections'); }, close(callback) { events.push('server'); callback(); } };
  await assert.rejects(launchTestBrowser(h.t, server, async () => { throw new Error('launch failed'); }), /launch failed/);
  await h.finish();
  assert.deepEqual(events, ['connections', 'server']);
});
test('GH-46 AC-10 browser cleanup still closes server if browser close fails', async () => {
  const events = [];
  const h = harness();
  const server = { closeAllConnections() { events.push('connections'); }, close(callback) { events.push('server'); callback(); } };
  await launchTestBrowser(h.t, server, async () => ({ async close() { events.push('browser'); throw new Error('close failed'); } }));
  await assert.rejects(h.finish(), /close failed/);
  assert.deepEqual(events, ['browser', 'connections', 'server']);
});

test('GH-46 AC-10 cleanup closes a server connection left open by browser', async () => {
  const server = createServer();
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const socket = connect(server.address().port, '127.0.0.1');
  await new Promise(resolve => socket.once('connect', resolve));
  const closed = new Promise(resolve => socket.once('close', resolve));
  const h = harness();
  let timer;
  try {
    await launchTestBrowser(h.t, server, async () => ({ async close() {} }));
    const timeout = new Promise((_, reject) => { timer = setTimeout(() => reject(new Error('open connection not closed')), 3000); });
    await Promise.race([Promise.all([h.finish(), closed]), timeout]);
    assert.equal(server.listening, false);
    assert.equal(socket.destroyed, true);
  } finally { clearTimeout(timer); socket.destroy(); server.closeAllConnections(); server.close(); }
});
test('GH-46 AC-10 cleanup retains both browser and server close errors', async () => {
  const h = harness();
  const browserError = new Error('browser close failed');
  const serverError = new Error('server close failed');
  const server = { closeAllConnections() {}, close(callback) { callback(serverError); } };
  await launchTestBrowser(h.t, server, async () => ({ async close() { throw browserError; } }));
  await assert.rejects(h.finish(), error => error instanceof AggregateError && error.errors.includes(browserError) && error.errors.includes(serverError));
});

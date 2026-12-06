import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createResourceSlot } from './resources.mjs';

function lease(name) {
  return { resource: { name }, releases: 0, release() { this.releases++; } };
}

test('GH-46 AC-10 resource slot handles fallback and late completion ownership', () => {
  const slot = createResourceSlot();
  const primary = slot.begin('primary', { fallbackId: 'fallback' });
  assert.equal(primary.signal.aborted, false);
  const retry = slot.complete(primary, { kind: 'failure', cause: 'missing' });
  assert.equal(retry.kind, 'retry');
  assert.equal(retry.ticket.id, 'fallback');
  const active = lease('fallback');
  assert.deepEqual(slot.complete(retry.ticket, { kind: 'success', lease: active }), { kind: 'applied' });
  assert.equal(slot.current, active.resource);
  assert.equal(slot.currentId, 'fallback');
  const pending = slot.begin('next');
  slot.dispose();
  slot.dispose();
  assert.equal(pending.signal.aborted, true);
  assert.equal(active.releases, 1);
  const late = lease('late');
  assert.deepEqual(slot.complete(pending, { kind: 'success', lease: late }), { kind: 'ignored' });
  assert.equal(late.releases, 1);
  assert.deepEqual(slot.complete(pending, { kind: 'success', lease: late }), { kind: 'ignored' });
  assert.equal(late.releases, 1);
  assert.throws(() => slot.begin('after'), /disposed/i);
});

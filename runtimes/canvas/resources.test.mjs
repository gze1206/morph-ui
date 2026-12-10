import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createResourceSlot } from './resources.mjs';

function lease(name) {
  return { resource: { name }, releases: 0, release() { this.releases++; } };
}

test('GH-46 AC-10 resource slot handles fallback and late completion ownership', () => {
  const slot = createResourceSlot(() => {});
  const primary = slot.begin('primary', { fallbackId: 'fallback' });
  assert.equal(primary.signal.aborted, false);
  const retry = slot.complete(primary, { kind: 'failure', cause: 'missing' });
  assert.equal(retry.kind, 'retry');
  assert.equal(retry.ticket.id, 'fallback');
  const active = lease('fallback');
  assert.deepEqual(slot.complete(retry.ticket, { kind: 'success', lease: active }), { kind: 'applied' });
  assert.equal(slot.current, active.resource);
  assert.equal(slot.currentId, 'fallback');
  assert.equal(slot.currentRequestId, 'primary');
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

test('GH-46 AC-10 resource failures and cancellation retain the active lease', () => {
  const slot = createResourceSlot();
  const active = lease('active');
  const first = slot.begin('active');
  slot.complete(first, { kind: 'success', lease: active });
  assert.deepEqual(slot.complete(first, { kind: 'success', lease: active }), { kind: 'ignored' });
  assert.equal(active.releases, 0);
  const failed = slot.begin('missing');
  const error = slot.complete(failed, { kind: 'failure', cause: 'not found' });
  assert.equal(error.diagnostic.code, 'resource-failed');
  assert.equal(error.diagnostic.cause, 'not found');
  assert.equal(slot.current, active.resource);
  const cancelled = slot.begin('cancelled');
  assert.equal(slot.cancel().diagnostic.code, 'resource-cancelled');
  assert.equal(cancelled.signal.aborted, true);
  assert.equal(slot.current, active.resource);
  slot.dispose();
  assert.equal(active.releases, 1);
});

test('GH-46 AC-10 resource callbacks cannot reenter the slot', () => {
  const slot = createResourceSlot();
  const pending = slot.begin('pending');
  let cancelError, releaseError;
  pending.signal.addEventListener('abort', () => { try { slot.begin('nested'); } catch (error) { cancelError = error.message; } });
  slot.cancel();
  assert.match(cancelError, /reentrant/i);
  const active = lease('active');
  active.release = () => { try { slot.dispose(); } catch (error) { releaseError = error.message; } active.releases++; };
  slot.complete(slot.begin('active'), { kind: 'success', lease: active });
  slot.dispose();
  assert.match(releaseError, /reentrant/i);
  assert.equal(active.releases, 1);
});

test('GH-46 AC-10 failed release also releases incoming owned lease', () => {
  const slot = createResourceSlot();
  const old = lease('old');
  old.release = () => { old.releases++; throw new Error('release failed'); };
  slot.complete(slot.begin('old'), { kind: 'success', lease: old });
  const next = lease('next');
  const result = slot.complete(slot.begin('next'), { kind: 'success', lease: next });
  assert.equal(result.diagnostic.code, 'resource-release-failed');
  assert.match(result.diagnostic.cause, /release failed/);
  assert.equal(old.releases, 1);
  assert.equal(next.releases, 1);
  slot.dispose();
});

test('GH-46 AC-10 resource completion snapshots its result discriminator once', () => {
  const slot = createResourceSlot();
  const ticket = slot.begin('image');
  const active = lease('image');
  let reads = 0;
  const result = { get kind() { return ++reads === 1 ? 'success' : 'failure'; }, lease: active };
  assert.deepEqual(slot.complete(ticket, result), { kind: 'applied' });
  assert.equal(reads, 1);
  assert.equal(slot.current, active.resource);
  slot.dispose();
  assert.equal(active.releases, 1);
});

test('GH-46 AC-10 resource reset releases current, cancels pending and stays reusable', () => {
  const slot = createResourceSlot();
  const active = lease('active');
  slot.complete(slot.begin('active'), { kind: 'success', lease: active });
  const pending = slot.begin('pending');
  slot.reset();
  assert.equal(pending.signal.aborted, true);
  assert.equal(active.releases, 1);
  assert.equal(slot.current, null);
  const late = lease('late');
  assert.deepEqual(slot.complete(pending, { kind: 'success', lease: late }), { kind: 'ignored' });
  assert.equal(late.releases, 1);
  const next = lease('next');
  assert.deepEqual(slot.complete(slot.begin('next'), { kind: 'success', lease: next }), { kind: 'applied' });
  slot.dispose();
  assert.equal(next.releases, 1);
});

test('GH-46 AC-10 resource options access cannot reenter the slot', () => {
  const slot = createResourceSlot();
  let blocked = false;
  const options = { get fallbackId() {
    try { slot.dispose(); } catch (error) { blocked = /reentrant/i.test(error.message); }
    return 'fallback';
  } };
  const ticket = slot.begin('primary', options);
  assert.equal(blocked, true);
  assert.equal(ticket.id, 'primary');
  assert.equal(slot.cancel().diagnostic.code, 'resource-cancelled');
  slot.dispose();
});

test('GH-46 AC-10 asynchronous late completion releases its lease once', async () => {
  const slot = createResourceSlot();
  const ticket = slot.begin('slow');
  let resolve;
  const completion = new Promise(done => { resolve = done; }).then(value => slot.complete(ticket, { kind: 'success', lease: value }));
  slot.reset();
  const late = lease('late');
  resolve(late);
  assert.deepEqual(await completion, { kind: 'ignored' });
  assert.equal(ticket.signal.aborted, true);
  assert.equal(late.releases, 1);
  slot.dispose();
});

test('GH-46 AC-10 resource release reports null and undefined failures', () => {
  for (const thrown of [null, undefined]) {
    const slot = createResourceSlot();
    const old = lease('old');
    old.release = () => { old.releases++; throw thrown; };
    slot.complete(slot.begin('old'), { kind: 'success', lease: old });
    const next = lease('next');
    const result = slot.complete(slot.begin('next'), { kind: 'success', lease: next });
    assert.equal(result.kind, 'rejected');
    assert.deepEqual(result.diagnostic, { code: 'resource-release-failed', severity: 'error', nodeId: null, field: 'resource', cause: String(thrown) });
    assert.equal(old.releases, 1);
    assert.equal(next.releases, 1);
    assert.equal(slot.current, null);
    slot.dispose();
  }
});

test('GH-46 AC-10 late release failure returns a diagnostic', () => {
  const slot = createResourceSlot();
  const ticket = slot.begin('late');
  slot.dispose();
  const late = lease('late');
  late.release = () => { late.releases++; throw null; };
  const result = slot.complete(ticket, { kind: 'success', lease: late });
  assert.equal(result.diagnostic.code, 'resource-release-failed');
  assert.equal(result.diagnostic.cause, 'null');
  assert.equal(late.releases, 1);
});

test('GH-46 AC-10 reset and disposal return cleanup diagnostics', () => {
  for (const operation of ['reset', 'dispose']) {
    const slot = createResourceSlot();
    const active = lease('active');
    active.release = () => { active.releases++; throw undefined; };
    slot.complete(slot.begin('active'), { kind: 'success', lease: active });
    const result = slot[operation]();
    assert.equal(result.diagnostic.code, 'resource-release-failed');
    assert.equal(result.diagnostic.cause, 'undefined');
    assert.equal(active.releases, 1);
    slot.dispose();
  }
});

test('GH-46 AC-10 resource completion diagnoses throwing host accessors without consuming the ticket', () => {
  for (const thrown of [null, undefined]) {
    const slot = createResourceSlot();
    const ticket = slot.begin('image');
    const broken = { kind: 'success', get lease() { throw thrown; } };
    const result = slot.complete(ticket, broken);
    assert.equal(result.kind, 'rejected');
    assert.equal(result.diagnostic.code, 'resource-invalid');
    assert.equal(result.diagnostic.cause, String(thrown));
    const valid = lease('image');
    assert.equal(slot.complete(ticket, { kind: 'success', lease: valid }).kind, 'applied');
    slot.dispose();
    assert.equal(valid.releases, 1);
  }
});

test('GH-46 AC-10 resource reports both release failures and consumes ownership once', () => {
  const slot = createResourceSlot();
  const old = lease('old'), next = lease('next');
  old.release = () => { old.releases++; throw null; };
  next.release = () => { next.releases++; throw undefined; };
  slot.complete(slot.begin('old'), { kind: 'success', lease: old });
  const ticket = slot.begin('next');
  const result = slot.complete(ticket, { kind: 'success', lease: next });
  assert.equal(result.diagnostic.code, 'resource-release-failed');
  assert.match(result.diagnostic.cause, /null/);
  assert.match(result.diagnostic.cause, /undefined/);
  assert.equal(slot.complete(ticket, { kind: 'success', lease: next }).kind, 'ignored');
  assert.equal(old.releases, 1);
  assert.equal(next.releases, 1);
  slot.dispose();
});

test('GH-46 AC-16 resource slot does not expose internal pending inspection', () => {
  const slot = createResourceSlot();
  assert.equal(Object.hasOwn(slot, 'isPending'), false);
  slot.dispose();
});

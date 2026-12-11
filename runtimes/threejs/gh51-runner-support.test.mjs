import test from 'node:test';
import assert from 'node:assert/strict';
import {withDeadline} from './gh51-runner-support.mjs';

// GH-51 AC-2: a stalled browser operation cannot wait indefinitely.
test('browser deadline rejects a stalled operation', async () => {
  await assert.rejects(withDeadline(new Promise(() => {}), 10), /timed out/);
});

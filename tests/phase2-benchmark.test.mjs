import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import test from 'node:test';

const replay = JSON.parse(readFileSync(new URL('./fixtures/phase2/replay.json', import.meta.url)));

test('GH-27 AC-1: manual wrappers implement the common clipped click and visibility replay', async () => {
  const {buildManualWrappers} = await import('../runtimes/threejs/benchmark-manual.js');
  const ui = buildManualWrappers();
  assert.equal(ui.root.children.length, 2);
  try {
    for (const step of replay.sequences.find(sequence => sequence.id === 'nested-wrappers').steps) {
      if (step.action === 'click') {
        const event = ui.pickAt(...step.point);
        assert.deepEqual(event ? [event] : [], step.expect.events);
      }
      if (step.action === 'state') ui.updateState(step.patch);
    }
  } finally {
    ui.dispose();
  }
});

import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { compileDsl } from '../../public-dsl/compiler.mjs';
import { createCanvasBackend } from './backend.mjs';

test('GH-157 AC-6 HUD declares health, score, pause and resume controls', async () => {
  const source = await readFile(new URL('../../examples/babylon-hud/hud.morph', import.meta.url), 'utf8');
  const compiled = compileDsl(source);
  assert.equal(compiled.ok, true, JSON.stringify(compiled.diagnostics));
  const c = { save(){}, restore(){}, clearRect(){}, beginPath(){}, rect(){}, clip(){}, fillRect(){} };
  const host = { status: () => 'ready', measure: () => ({width: 1, height: 1}), draw() {} };
  const result = createCanvasBackend(compiled.document, {context:c, text:{host,fontId:'sans-serif'}});
  assert.equal(result.ok, true, JSON.stringify(result.diagnostic));
  const ui = result.instance;
  ui.setState('hpRatio', '0.5'); ui.setState('score', '42'); ui.setState('paused', 'false');
  assert.equal(ui.render().ok, true);
  assert.equal(ui.clickAt(275, 15).event, 'pause');
  ui.setState('paused', 'true');
  assert.equal(ui.clickAt(160, 100).event, 'resume');
  ui.dispose();
});


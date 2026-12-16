import { Engine, Scene, FreeCamera, Vector3, HemisphericLight, MeshBuilder } from '@babylonjs/core';
import { createCanvasBackend, createBrowserTextHost } from '../../runtimes/canvas/index.mjs';
import { compileDsl } from '../../public-dsl/compiler.mjs';
import source from './hud.morph';

const stage = document.querySelector('#stage');
const game = document.querySelector('#game');
const overlay = document.querySelector('#overlay');
const context = overlay.getContext('2d');
const engine = new Engine(game, true);
const scene = new Scene(engine);
const camera = new FreeCamera('camera', new Vector3(0, 2, -6), scene);
camera.setTarget(Vector3.Zero());
new HemisphericLight('light', new Vector3(0, 1, 0), scene);
MeshBuilder.CreateBox('box', {}, scene);
const compiled = compileDsl(source);
if (!compiled.ok) throw new Error(JSON.stringify(compiled.diagnostics));
await document.fonts.ready;
const created = createCanvasBackend(compiled.document, {context, text:{host:createBrowserTextHost(context), fontId:'sans-serif'}});
if (!created.ok) throw new Error(JSON.stringify(created.diagnostic));
const ui = created.instance;
ui.setState('hpRatio', '0.7'); ui.setState('score', '42'); ui.setState('paused', 'false');
function resize() {
  engine.resize();
  const r = stage.getBoundingClientRect();
  const scale = Math.min(r.width / 320, r.height / 180);
  const dpr = window.devicePixelRatio || 1;
  overlay.style.width = `${320 * scale}px`; overlay.style.height = `${180 * scale}px`;
  overlay.width = Math.round(320 * dpr); overlay.height = Math.round(180 * dpr);
  context.setTransform(overlay.width / 320, 0, 0, overlay.height / 180, 0, 0);
}
stage.addEventListener('pointerdown', event => {
  const r = overlay.getBoundingClientRect();
  const x = (event.clientX - r.left) * 320 / r.width;
  const y = (event.clientY - r.top) * 180 / r.height;
  const hit = ui.clickAt(x, y);
  if (hit) {
    event.stopPropagation();
    if (hit.event === 'pause') ui.setState('paused', 'true');
    if (hit.event === 'resume') ui.setState('paused', 'false');
  }
}, true);
window.addEventListener('resize', resize);
resize();
function renderFrame() { scene.render(); const result = ui.render(); if (!result.ok && result.diagnostic.code !== 'font-pending') console.error(result.diagnostic); }
engine.runRenderLoop(renderFrame);
window.example = { ui, engine, resize, renderFrame };

window.exampleReady = performance.now();

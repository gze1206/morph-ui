import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { validateUil } from '../runtimes/threejs/uil-loader.js';
import { compileDsl } from './compiler.mjs';

test('GH-5 AC-1 emits UIL v1 with ordered children, layout, click and binding', () => {
  const result = compileDsl(`ui sample 100 60 {
    panel {
      size 100 60;
      row actions {
        at -1.5 4;
        size 90 20;
        gap 3;
        button open { size 20 15; text "열기"; click "inventory.open"; }
        label { size 30 15; text "Gold"; bindText "Gold {gold}"; }
      }
    }
  }`);
  assert.deepEqual(result, { ok: true, document: {
    version: 1,
    name: 'sample',
    viewport: { width: 100, height: 60 },
    root: {
      id: 'sample/i0', kind: 'panel', layout: { x: 0, y: 0, width: 100, height: 60 }, style: {},
      children: [{
        id: 'sample/i0/nactions', kind: 'panel', layout: { x: -1.5, y: 4, width: 90, height: 20 }, style: {},
        children: [
          { id: 'sample/i0/nactions/nopen', kind: 'button', layout: { x: 0, y: 0, width: 20, height: 15 },
            style: {}, text: '열기', events: { click: 'inventory.open' }, children: [] },
          { id: 'sample/i0/nactions/i1', kind: 'label', layout: { x: 23, y: 0, width: 30, height: 15 },
            style: {}, text: 'Gold', bind: { text: 'Gold {gold}' }, children: [] },
        ],
      }],
    },
  } });
});

test('GH-5 AC-1 reports the UTF-16 offset and line and column of an invalid property', () => {
  const source = 'ui sample 100 60 {\r\n  panel { size 100 60;\r\n    background "bad";\r\n  }\r\n}';
  const result = compileDsl(source);
  assert.equal(result.ok, false);
  assert.equal(result.diagnostics[0].code, 'invalid-value');
  assert.deepEqual(result.diagnostics[0].position, { offset: source.indexOf('"bad"'), line: 3, column: 16 });
});

const fixtures = new URL('../tests/fixtures/', import.meta.url);
const cases = JSON.parse(readFileSync(new URL('uil-v1/cases.json', fixtures), 'utf8'));
for (const id of ['inventory', 'hud']) {
  test('GH-5 AC-2 matches the shared UIL v1 ' + id + ' fixture', () => {
    const example = new URL('./examples/' + id + '.morph', import.meta.url);
    assert.ok(existsSync(example), 'The ' + id + ' DSL example is required');
    const fixture = cases.find(entry => entry.id === id);
    const expected = JSON.parse(readFileSync(new URL(fixture.path, fixtures), 'utf8'));
    const result = compileDsl(readFileSync(example, 'utf8'));
    assert.equal(result.ok, true, JSON.stringify(result.diagnostics));
    assert.deepEqual(validateUil(result.document), expected);
  });
}

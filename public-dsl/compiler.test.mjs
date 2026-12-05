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

test('GH-5 AC-1 reports an earlier syntax error before an unrelated lexical error', () => {
  const source = 'ui demo 1 1 { panel { size 1 1; unknown 1; @ } }';
  const result = compileDsl(source);
  const offset = source.indexOf('unknown');
  assert.equal(result.ok, false);
  assert.equal(result.diagnostics[0].code, 'invalid-property');
  assert.deepEqual(result.diagnostics[0].position, { offset, line: 1, column: offset + 1 });
});

test('GH-5 AC-1 reports a duplicate sibling name before errors in its body', () => {
  const source = ui('panel same { size 1 1; } panel same { @ }');
  const result = compileDsl(source);
  const offset = source.lastIndexOf('same');
  assert.equal(result.ok, false);
  assert.equal(result.diagnostics[0].code, 'duplicate-name');
  assert.deepEqual(result.diagnostics[0].position, { offset, line: 1, column: offset + 1 });
});

test('GH-5 AC-1 keeps the first grid cell at zero when unused spacing is large', () => {
  const result = compileDsl(ui('grid { cells 1 1e308 1e308 1e308 1e308; ' + panel('') + ' }'));
  assert.equal(result.ok, true, JSON.stringify(result.diagnostics));
  const [grid] = result.document.root.children;
  assert.deepEqual(grid.children[0].layout, { x: 0, y: 0, width: 1, height: 1 });
  assert.deepEqual(grid.layout, { x: 0, y: 0, width: 1e308, height: 1e308 });

  const source = ui('grid { cells 2 1e308 1 1e308 0; }');
  const overflow = compileDsl(source);
  assert.equal(overflow.ok, false);
  assert.equal(overflow.diagnostics[0].code, 'invalid-layout');
  assert.equal(overflow.diagnostics[0].position.offset, source.indexOf('cells'));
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

const panel = contents => 'panel { size 1 1; ' + contents + ' }';
const ui = contents => 'ui sample 1 1 { ' + panel(contents) + ' }';

function assertRejected(source, code) {
  const result = compileDsl(source);
  assert.equal(result.ok, false, 'Expected rejection with ' + code);
  assert.equal(result.diagnostics[0].code, code);
  assert.ok(result.diagnostics[0].position.offset >= 0);
}

test('GH-5 AC-3 rejects syntax and values outside the public grammar', () => {
  for (const [source, code] of [
    [null, 'invalid-source'],
    [ui('import "node:fs";'), 'invalid-property'],
    [ui('for item { panel { size 1 1; } }'), 'invalid-property'],
    [ui('label { size 1 1; text ("call"); }'), 'unexpected-character'],
    [ui('image "../private.png";'), 'invalid-value'],
    [ui('image "https://example.com/a.png";'), 'invalid-value'],
    [ui('image "toString";'), 'invalid-value'],
    [ui('bindImage "__proto__";'), 'invalid-value'],
    [ui('button { size 1 1; text ""; bindText "{constructor}"; }'), 'invalid-value'],
    [ui('panel repeated { size 1 1; } panel repeated { size 1 1; }'), 'duplicate-name'],
    [ui('at 0 0; at 1 1;'), 'duplicate-property'],
    [ui('at 1e309 0;'), 'invalid-value'],
    [ui('panel { size -1 0; }'), 'invalid-value'],
    [ui('image "button"; imageSlice 0 1.25 1 1;'), 'invalid-value'],
    [ui('panel { click "open"; size 1 1; }'), 'invalid-property'],
    [ui('label { size 1 1; }'), 'missing-property'],
    [ui('label { size 1 1; text "\u0000"; }'), 'unexpected-character'],
  ]) assertRejected(source, code);
});

test('GH-5 AC-3 rejects a rounded fraction or non-integer spelling in integer fields', () => {
  for (const number of ['1.0000000000000001', '1.0', '1e0']) {
    assertRejected(ui('grid { cells ' + number + ' 1 1 0 0; }'), 'invalid-value');
    assertRejected(ui('image "button"; imageSlice 0 ' + number + ' 1 1;'), 'invalid-value');
  }
  assert.equal(compileDsl(ui('grid { cells 2147483647 1 1 0 0; }')).ok, true);
  assert.equal(compileDsl(ui('image "button"; imageSlice 0 2147483647 1 1;')).ok, true);
  assertRejected(ui('grid { cells 2147483648 1 1 0 0; }'), 'invalid-value');
  assertRejected(ui('image "button"; imageSlice 0 2147483648 1 1;'), 'invalid-value');
});

test('GH-5 AC-3 bounds the UTF-8 source size before tokenization', () => {
  const base = ui('') + '//';
  const remaining = 65536 - Buffer.byteLength(base);
  const atLimit = base + '한'.repeat(Math.floor(remaining / 3)) + ' '.repeat(remaining % 3);
  assert.equal(Buffer.byteLength(atLimit), 65536);
  assert.equal(compileDsl(atLimit).ok, true);
  assertRejected(atLimit + ' ', 'source-limit');
  assertRejected(' '.repeat(65537), 'source-limit');
});

test('GH-5 AC-3 bounds the number of tokens', () => {
  const label = name => 'label ' + name + ' { size 1 1; text ""; at 0 0; clip false; }';
  const unnamed = label('').repeat(479);
  const named = label('first') + label('second');
  assert.equal(compileDsl(ui(unnamed + named)).ok, true);
  assertRejected(ui(unnamed + named.replace('clip false;', 'clip false; fontSize 1;')), 'token-limit');
});

test('GH-5 AC-3 bounds decoded literals, names and numeric tokens', () => {
  const labels = text => ui('label { size 1 1; text "' + text + '"; }');
  const escaped = '\\uD55C'.repeat(1024);
  assert.equal(compileDsl(labels(escaped)).ok, true);
  assertRejected(labels(escaped + 'a'), 'literal-limit');
  assertRejected(labels('한'.repeat(1025)), 'literal-limit');
  assertRejected(ui('panel ' + 'a'.repeat(1025) + ' { size 1 1; }'), 'literal-limit');
  assertRejected(ui('at 0.' + '1'.repeat(1024) + ' 0;'), 'literal-limit');
});

test('GH-5 AC-3 bounds both depth and node count', () => {
  let nested = '';
  for (let i = 0; i < 23; i++) nested = panel(nested);
  assert.equal(compileDsl(ui(nested)).ok, true);
  assertRejected(ui(panel(nested)), 'depth-limit');
  assert.equal(compileDsl(ui(panel('').repeat(511))).ok, true);
  assertRejected(ui(panel('').repeat(512)), 'node-limit');
});

test('GH-5 AC-3 bounds serialized UTF-8 output including repeated IDs', () => {
  const prefix = 'ui sample 1 1 { panel ' + 'a'.repeat(1024) + ' { size 1 1; ';
  const label = text => 'label { size 1 1; text "' + text + '"; }';
  const base = compileDsl(prefix + label('').repeat(100) + ' } }');
  assert.equal(base.ok, true);
  let extra = 131072 - Buffer.byteLength(JSON.stringify(base.document));
  let body = '';
  for (let i = 0; i < 100; i++) {
    const length = Math.min(1000, extra);
    body += label('a'.repeat(length));
    extra -= length;
  }
  assert.equal(extra, 0);
  const atLimit = compileDsl(prefix + body + ' } }');
  assert.equal(atLimit.ok, true);
  assert.equal(Buffer.byteLength(JSON.stringify(atLimit.document)), 131072);
  assertRejected(prefix + body.replace('text "a', 'text "한a') + ' } }', 'output-limit');
});

import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';

const fixtureRoot = new URL('./fixtures/', import.meta.url);
const readFixture = (path) => JSON.parse(readFileSync(new URL(path, fixtureRoot), 'utf8'));

function loadCaseDocuments(cases) {
  const documents = new Map();
  for (const entry of cases) {
    assert.match(entry.source, /^(?:inventory|uil-v1|phase2)\/[a-z0-9-]+\.json$/);
    const source = readFixture(entry.source);
    const document = entry.variant ? source[entry.variant] : source;
    assert.ok(!documents.has(entry.id), `Duplicate case ${entry.id}`);
    documents.set(entry.id, document);
  }
  return documents;
}

function indexNodes(root) {
  const nodes = new Map();
  function walk(node, parentX, parentY) {
    const { x, y, width, height } = node.layout;
    assert.ok(!nodes.has(node.id), `Duplicate node ${node.id}`);
    assert.ok([x, y, width, height].every(Number.isFinite), `Invalid layout for ${node.id}`);
    assert.ok(width >= 0 && height >= 0, `Negative size for ${node.id}`);
    const absolute = [parentX + x, parentY + y, width, height];
    nodes.set(node.id, { node, absolute });
    for (const child of node.children) walk(child, absolute[0], absolute[1]);
  }
  walk(root, 0, 0);
  return nodes;
}

test('GH-25 AC-1: common UIL cases preserve layout, hierarchy and visual declarations', () => {
  const { cases } = readFixture('phase2/cases.json');
  const documents = loadCaseDocuments(cases);
  const scenarios = ['inventory-24', 'inventory-100', 'hud', 'wrappers'];
  for (const id of scenarios) {
    const entry = cases.find((candidate) => candidate.id === id);
    assert.ok(entry, `Missing common case ${id}`);
    const document = documents.get(id);
    assert.equal(document.version, 1, id);
    assert.equal(document.root.id, entry.root, id);
    assert.deepEqual([document.viewport.width, document.viewport.height], entry.viewport, id);
    const nodes = indexNodes(document.root);
    assert.ok(entry.nodes.length >= 3, `Missing representative observations for ${id}`);
    for (const expected of entry.nodes) {
      const actual = nodes.get(expected.id);
      assert.ok(actual, `Missing node ${expected.id}`);
      assert.deepEqual(actual.absolute, expected.absolute, expected.id);
      if (expected.children) {
        assert.deepEqual(actual.node.children.map((child) => child.id), expected.children, expected.id);
      }
      for (const [field, value] of Object.entries(expected.style ?? {})) {
        assert.deepEqual(actual.node.style[field], value, `${expected.id}.${field}`);
      }
    }
    if (id.startsWith('inventory-')) {
      const { node: grid } = nodes.get(entry.slots);
      assert.equal(grid.kind, 'grid');
      assert.deepEqual(grid.children.map((node) => node.id),
        Array.from({ length: Number(id.split('-')[1]) }, (_, index) => `${entry.slots}/nslot-${index}`));
    }
  }
});

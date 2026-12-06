import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
const readme = readFileSync(new URL('../README.md', import.meta.url), 'utf8');
test('GH-42 AC-5 documents frameworks and compatibility dependency', () => {
  assert.match(readme, /netstandard2\.1/);
  assert.match(readme, /System\.Text\.Json/);
});
test('GH-42 AC-9 documents Windows PATH and Godot', () => {
  assert.match(readme, /8191/);
  assert.match(readme, /GODOT_BIN/);
  assert.match(readme, /4\.5\.1/);
});

test('GH-42 AC-5 README does not instruct use of the old SDK', () => {
  assert.doesNotMatch(readme, /10\.0\.300/);
});

test('GH-42 AC-5 SDK provenance records an official SHA-512 comparison', () => {
  const evidence = readFileSync(new URL('../docs/benchmarks/gh-42/README.md', import.meta.url), 'utf8');
  assert.match(evidence, /SHA-512/);
  assert.match(evidence, /9beef28998c50eaa011f4241ff71c8c450c76a8556eda084d1f9857de3d6b5d9b136144a3e1a98b9f9b3e1e2fe50b06fff4c2f3b41208780a800408859084591/i);
});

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

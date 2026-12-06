import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

// GH-32 AC-2
 test('EditMode results include both inventory resolved style cases', () => {
  const xml = readFileSync('runtimes/unity/TestResults.xml', 'utf8');
  for (const fixture of ['inventory-24', 'inventory-100']) {
    const name = `ImportsSharedInventoryResolvedStyle(&quot;${fixture}&quot;)`;
    const entry = xml.split('\n').find(line => line.includes(name));
    assert.ok(entry, `missing EditMode result for ${fixture} resolved style`);
    assert.match(entry, /result="Passed"/);
  }
});

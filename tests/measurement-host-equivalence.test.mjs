import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';

// GH-164 AC-2: the host returns the same SHA-256 bytes as the JavaScript reference.
test('GH-164 AC-2 compares SHA-256 for fixed UTF-8 input', () => {
  const input = '한글\n';
  const expected = createHash('sha256').update(input, 'utf8').digest('hex');
  const run = spawnSync('dotnet', ['run', '--project', 'tools/MeasurementHost', '--', 'sha256'], {
    input, encoding: 'utf8', timeout: 120000,
  });
  assert.equal(run.status, 0, run.stderr);
  assert.equal(run.stdout.trim(), expected);
});

// GH-164 AC-3: compare JavaScript property order, escapes, Unicode and numeric rendering byte for byte.
test('GH-164 AC-3 compares JSON.stringify bytes for fixed cases', () => {
  const values = [
    {z: '한글😀<>+\n', '10': 10, '2': 2, a: -0, decimal: 1e-7, whole: 1e20},
    [null, true, 0.000001, 1e21, '"\\\t', {line: '\u2028'}],
  ];
  for (const value of values) {
    const expected = JSON.stringify(value);
    const run = spawnSync('dotnet', ['run', '--project', 'tools/MeasurementHost', '--', 'stringify'], {
      input: JSON.stringify(value, null, 2), encoding: 'utf8', timeout: 120000,
    });
    assert.equal(run.status, 0, run.stderr);
    assert.equal(run.stdout, expected);
  }
});

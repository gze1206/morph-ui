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

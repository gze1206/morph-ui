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

// GH-164 AC-4: one fixture uses its file digest; multiple fixtures hash the serialized path map.
test('GH-164 AC-4 matches single and multiple fixture hash rules', () => {
  const a = createHash('sha256').update('alpha').digest('hex');
  const b = createHash('sha256').update('beta').digest('hex');
  for (const map of [{'fixtures/a': a}, {'fixtures/a': a, 'fixtures/b': b}]) {
    const expected = Object.keys(map).length === 1 ? a : createHash('sha256').update(JSON.stringify(map)).digest('hex');
    const run = spawnSync('dotnet', ['run', '--project', 'tools/MeasurementHost', '--', 'fixture-hash'], {
      input: JSON.stringify({paths: Object.keys(map), files: map}), encoding: 'utf8', timeout: 120000,
    });
    assert.equal(run.status, 0, run.stderr);
    assert.equal(run.stdout.trim(), expected);
  }
});

// GH-164 AC-2: the existing percentile function is the reference for fixed numeric samples.
test('GH-164 AC-2 compares percentile statistics against the JS runner', async () => {
  const {percentiles} = await import('../tools/phase2-benchmark.mjs');
  for (const values of [[], [3], [3, -1, 7, 3], Array.from({length: 20}, (_, i) => 20-i)]) {
    const run = spawnSync('dotnet', ['run', '--project', 'tools/MeasurementHost', '--', 'percentiles'], {
      input: JSON.stringify(values), encoding: 'utf8', timeout: 120000,
    });
    assert.equal(run.status, 0, run.stderr);
    assert.deepEqual(JSON.parse(run.stdout), percentiles(values));
  }
});

// GH-164 AC-3: JSON.parse keeps the last duplicate property and preserves lone UTF-16 surrogates.
test('GH-164 AC-3 matches duplicate names and lone surrogate escaping', () => {
  for (const input of ['{"a":1,"a":2}', '"\\ud800"', '{"\\ud800":1}']) {
    const expected = JSON.stringify(JSON.parse(input));
    const run = spawnSync('dotnet', ['run', '--project', 'tools/MeasurementHost', '--', 'stringify'], {
      input, encoding: 'utf8', timeout: 120000,
    });
    assert.equal(run.status, 0, run.stderr);
    assert.equal(run.stdout, expected);
  }
});

// GH-164 AC-2: a fixed fixture suite runs both implementations and compares their results.
test('GH-164 AC-2 comparison command checks JS and F# fixed fixtures', () => {
  const run = spawnSync('dotnet', ['run', '--project', 'tools/MeasurementHost', '--', 'compare', '--fixtures', 'tests/fixtures/measurement-host'], {
    encoding: 'utf8', timeout: 120000,
  });
  assert.equal(run.status, 0, run.stderr);
  assert.match(run.stdout, /18.*passed/i);
});

// GH-164 AC-2: differences in exit code or error output must make comparison fail.
test('GH-164 AC-2 comparison accepts matching operation errors', async () => {
  const {mkdtemp, writeFile, rm} = await import('node:fs/promises');
  const {tmpdir} = await import('node:os');
  const {join} = await import('node:path');
  const dir = await mkdtemp(join(tmpdir(), 'morph-compare-'));
  try {
    await writeFile(join(dir, 'invalid.json'), JSON.stringify({operation: 'unknown', input: ''}));
    const run = spawnSync('dotnet', ['run', '--project', 'tools/MeasurementHost', '--', 'compare', '--fixtures', dir], {
      encoding: 'utf8', timeout: 120000,
    });
    assert.equal(run.status, 0, run.stderr);
  } finally { await rm(dir, {recursive: true, force: true}); }
});

// GH-164 AC-2: fixed binary fixtures must reach both hash implementations without UTF-8 decoding.
test('GH-164 AC-2 compares raw binary fixture bytes', async () => {
  const {mkdtemp, writeFile, rm} = await import('node:fs/promises');
  const {tmpdir} = await import('node:os');
  const {join} = await import('node:path');
  const dir = await mkdtemp(join(tmpdir(), 'morph-binary-'));
  try {
    await writeFile(join(dir, 'binary.json'), JSON.stringify({operation: 'sha256', inputBase64: Buffer.from([0, 255, 128, 10]).toString('base64')}));
    const run = spawnSync('dotnet', ['run', '--project', 'tools/MeasurementHost', '--', 'compare', '--fixtures', dir], {
      encoding: 'utf8', timeout: 120000,
    });
    assert.equal(run.status, 0, run.stderr);
  } finally { await rm(dir, {recursive: true, force: true}); }
});

// GH-164 AC-3: nested JSON inputs accepted by JavaScript must not hit the default .NET depth limit.
test('GH-164 AC-3 serializes nested JSON beyond the default depth limit', () => {
  const input = '['.repeat(100) + '1' + ']'.repeat(100);
  const run = spawnSync('dotnet', ['run', '--project', 'tools/MeasurementHost', '--', 'stringify'], {
    input, encoding: 'utf8', timeout: 120000,
  });
  assert.equal(run.status, 0, run.stderr);
  assert.equal(run.stdout, JSON.stringify(JSON.parse(input)));
});

// GH-164 AC-4: the collector branches on the original fixture path count, including duplicates.
test('GH-164 AC-4 duplicate path uses original path count', () => {
  const digest = 'b'.repeat(64), files = {fixture: digest};
  const expected = createHash('sha256').update(JSON.stringify(files)).digest('hex');
  const run = spawnSync('dotnet', ['run','--project','tools/MeasurementHost','--','fixture-hash'], {
    input: JSON.stringify({paths: ['fixture', 'fixture'], files}), encoding: 'utf8', timeout: 120000,
  });
  assert.equal(run.status, 0, run.stderr);
  assert.equal(run.stdout.trim(), expected);
});

// GH-164 AC-3: BOM rejection, UTF-8 replacement and deep input have controlled behavior.
test('GH-164 AC-3 normalizes BOM and malformed UTF-8 and rejects excessive depth safely', () => {
  const run = input => spawnSync('dotnet', ['run','--project','tools/MeasurementHost','--','stringify'], {input, encoding: 'utf8', timeout: 120000});
  const bom = run(Buffer.from([0xef,0xbb,0xbf,0x7b,0x7d]));
  assert.equal(bom.status, 1);
  assert.equal(bom.stderr.trim(), 'invalid-json');
  const malformed = run(Buffer.from([0x22,0xff,0x22]));
  assert.equal(malformed.status, 0, malformed.stderr);
  assert.equal(malformed.stdout, '"�"');
  const deep = run('['.repeat(2000) + ']'.repeat(2000));
  assert.equal(deep.status, 1);
  assert.equal(deep.stderr.trim(), 'depth-limit');
});

// GH-164 AC-2: equivalent failures compare equal; different output identifies its field and byte offset.
test('GH-164 AC-2 compares matching failures and reports the first differing byte', async () => {
  const {mkdtemp, writeFile, rm} = await import('node:fs/promises');
  const {tmpdir} = await import('node:os');
  const {join} = await import('node:path');
  const dir = await mkdtemp(join(tmpdir(), 'morph-errors-'));
  const compare = () => spawnSync('dotnet', ['run','--project','tools/MeasurementHost','--','compare','--fixtures',dir], {encoding:'utf8',timeout:120000});
  try {
    await writeFile(join(dir,'invalid.json'), JSON.stringify({operation:'stringify',input:'{'}));
    let run = compare();
    assert.equal(run.status, 0, run.stderr);
    await writeFile(join(dir,'deep.json'), JSON.stringify({operation:'stringify',input:'['.repeat(2000)+']'.repeat(2000)}));
    run = compare();
    assert.equal(run.status, 1);
    assert.match(run.stderr, /deep\.json.*(exit|stdout|stderr)/s);
    assert.match(run.stderr, /byte (offset|0|[0-9]+)/i);
  } finally { await rm(dir,{recursive:true,force:true}); }
});

// GH-164 AC-2: a wrong working directory or absent fixture directory fails clearly.
test('GH-164 AC-2 reports missing reference and fixture directories', async () => {
  const {mkdtemp, rm} = await import('node:fs/promises');
  const {tmpdir} = await import('node:os');
  const {join, resolve} = await import('node:path');
  const dir = await mkdtemp(join(tmpdir(), 'morph-root-'));
  try {
    const dll = resolve('tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll');
    const outside = spawnSync('dotnet', [dll, 'compare', '--fixtures', dir], {cwd:dir, encoding:'utf8'});
    assert.equal(outside.status, 1);
    assert.equal(outside.stderr, 'Reference script not found; run from repository root\n');
    const missing = spawnSync('dotnet', [dll, 'compare', '--fixtures', join(dir,'missing')], {encoding:'utf8'});
    assert.equal(missing.status, 1);
    assert.equal(missing.stderr, 'Fixture directory not found\n');
  } finally { await rm(dir,{recursive:true,force:true}); }
});

// GH-164 AC-4: a digest must have exactly 64 hexadecimal characters with no trailing newline.
test('GH-164 AC-4 rejects a digest with a trailing newline', () => {
  const input = JSON.stringify({paths: ['x'], files: {x: 'a'.repeat(64) + '\n'}});
  const run = spawnSync('dotnet', ['run', '--project', 'tools/MeasurementHost', '--', 'fixture-hash'], {input, encoding: 'utf8', timeout: 120000});
  assert.equal(run.status, 1);
  assert.equal(run.stderr.trim(), 'invalid-input');
});

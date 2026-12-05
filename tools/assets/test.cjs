const assert = require('node:assert/strict');
const fs = require('node:fs');
const { tmpdir } = require('node:os');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const root = path.resolve(__dirname, '../..');
function pngFiles(assets, dir = '') {
  return fs.readdirSync(path.join(assets, dir), { withFileTypes: true }).flatMap(entry => {
    const rel = path.posix.join(dir, entry.name);
    return entry.isDirectory() ? pngFiles(assets, rel) : entry.isFile() && rel.toLowerCase().endsWith('.png') ? [rel] : [];
  });
}

const sandbox = fs.mkdtempSync(path.join(tmpdir(), 'morph-assets-'));
try {
  const assets = path.join(sandbox, 'games/assets');
  fs.cpSync(path.join(root, 'games/assets'), assets, { recursive: true });
  fs.mkdirSync(path.join(sandbox, 'demo'));
  const generator = path.join(sandbox, 'tools/assets/generate.cjs');
  fs.mkdirSync(path.dirname(generator), { recursive: true });
  fs.copyFileSync(path.join(__dirname, 'generate.cjs'), generator);

  const run = () => execFileSync(process.execPath, [generator], { cwd: sandbox });
  const manifestPath = path.join(assets, 'manifest.json');
  const generatedPath = path.join(sandbox, 'demo/GameAssets.fs');
  run();
  const manifest = fs.readFileSync(manifestPath, 'utf8');
  const generated = fs.readFileSync(generatedPath, 'utf8');
  run();
  assert.equal(fs.readFileSync(manifestPath, 'utf8'), manifest);
  assert.equal(fs.readFileSync(generatedPath, 'utf8'), generated);

  const parsed = JSON.parse(manifest);
  assert.deepEqual(parsed.images.map(x => x.path).sort(), pngFiles(assets).sort());
  for (const asset of parsed.images) {
    const data = fs.readFileSync(path.join(assets, asset.path));
    assert.equal(data.readUInt32BE(16), asset.width);
    assert.equal(data.readUInt32BE(20), asset.height);
  }
  console.log('Asset generation is deterministic and manifest images match disk.');
} finally {
  fs.rmSync(sandbox, { recursive: true, force: true });
}

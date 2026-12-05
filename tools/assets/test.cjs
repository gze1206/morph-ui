const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const root = path.resolve(__dirname, '../..');
const run = () => execFileSync('node', [path.join(__dirname, 'generate.cjs')], { cwd: root });
run();
const manifestPath = path.join(root, 'games/assets/manifest.json');
const generatedPath = path.join(root, 'demo/GameAssets.fs');
const manifest = fs.readFileSync(manifestPath, 'utf8');
const generated = fs.readFileSync(generatedPath, 'utf8');
run();
assert.equal(fs.readFileSync(manifestPath, 'utf8'), manifest);
assert.equal(fs.readFileSync(generatedPath, 'utf8'), generated);
const parsed = JSON.parse(manifest);
function pngFiles(dir = '') {
  return fs.readdirSync(path.join(root, 'games/assets', dir), { withFileTypes: true }).flatMap(entry => {
    const rel = path.posix.join(dir, entry.name);
    return entry.isDirectory() ? pngFiles(rel) : entry.isFile() && rel.toLowerCase().endsWith('.png') ? [rel] : [];
  });
}
assert.deepEqual(parsed.images.map(x => x.path).sort(), pngFiles().sort());
for (const asset of parsed.images) {
  const data = fs.readFileSync(path.join(root, 'games/assets', asset.path));
  assert.equal(data.readUInt32BE(16), asset.width);
  assert.equal(data.readUInt32BE(20), asset.height);
}
console.log('Asset generation is deterministic and manifest images match disk.');

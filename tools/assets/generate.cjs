const fs = require('node:fs');
const path = require('node:path');
const root = path.resolve(__dirname, '../..');
const dir = path.join(root, 'games/assets');
const json = p => JSON.parse(fs.readFileSync(path.join(dir, p), 'utf8'));
const slices = json('ui/slices.json').images;
const items = json('items/index.json');
const rarity = json('ui/rarity.json');
function scan(folder = '') {
  return fs.readdirSync(path.join(dir, folder), { withFileTypes: true }).sort((a,b) => a.name.localeCompare(b.name, 'en')).flatMap(entry => {
    const rel = path.posix.join(folder, entry.name);
    if (entry.isDirectory()) return scan(rel);
    if (!entry.isFile() || !rel.toLowerCase().endsWith('.png')) return [];
    const bytes = fs.readFileSync(path.join(dir, rel));
    if (bytes.length < 24 || bytes.subarray(0, 8).toString('hex') !== '89504e470d0a1a0a' || bytes.toString('ascii', 12, 16) !== 'IHDR') throw Error(`Invalid PNG: ${rel}`);
    const slice = rel.startsWith('ui/') ? slices[rel.slice(3)] ?? null : null;
    return [{ path: rel, width: bytes.readUInt32BE(16), height: bytes.readUInt32BE(20), slice }];
  });
}
const images = scan();
for (const key of Object.keys(slices)) if (!images.some(x => x.path === `ui/${key}`)) throw Error(`Slice image missing: ${key}`);
for (const item of items) if (!images.some(x => x.path === `items/${item.id}.png`)) throw Error(`Item image missing: ${item.id}`);
const manifest = { images, items, rarity };
fs.writeFileSync(path.join(dir, 'manifest.json'), JSON.stringify(manifest, null, 2) + '\n');
// Generate the API from the serialized manifest so it is the single input.
const data = json('manifest.json');
const ident = name => {
  const parts = name.replace(/\.[^.]+$/, '').split(/[^a-zA-Z0-9]+/).filter(Boolean);
  if (!parts.length || !/^[a-zA-Z]/.test(parts[0])) throw Error(`Invalid identifier: ${name}`);
  return parts[0][0].toLowerCase() + parts[0].slice(1) + parts.slice(1).map(s => s[0].toUpperCase() + s.slice(1)).join('');
};
const quote = s => JSON.stringify(s);
const lines = ['// 생성 파일, 편집 금지. 재생성: node tools/assets/generate.cjs', 'module GameAssets', '', 'open Morph.Core.Assets', ''];
function assetModule(title, assets, depth) {
  const indent = ' '.repeat(depth);
  lines.push(`${indent}module ${title} =`);
  const seen = new Set();
  for (const asset of assets) {
    const name = ident(path.posix.basename(asset.path));
    if (seen.has(name)) throw Error(`Identifier collision in ${title}: ${name}`);
    seen.add(name);
    const s = asset.slice;
    const slice = s ? `Some (${s.left}, ${s.top}, ${s.right}, ${s.bottom})` : 'None';
    lines.push(`${indent}    let ${name}: ImageAsset = { Path = ${quote(asset.path)}; Width = ${asset.width}; Height = ${asset.height}; Slice = ${slice} }`);
  }
  return seen;
}
assetModule('Ui', data.images.filter(x => /^ui\/[^/]+\.png$/.test(x.path)), 0);
lines.push('');
assetModule('Rarity', data.images.filter(x => x.path.startsWith('ui/rarity/')), 4);
lines.push('');
const itemAssets = data.images.filter(x => /^items\/[^/]+\.png$/.test(x.path));
const itemNames = assetModule('Items', itemAssets, 0);
if (itemNames.has('all')) throw Error('Identifier collision in Items: all');
lines.push(`    let all = [ ${data.items.map(x => ident(x.id + '.png')).join('; ')} ]`, '');
lines.push('module Fonts =', '    let galmuri = "fonts/Galmuri11-Bold.ttf"', '');
fs.writeFileSync(path.join(root, 'demo/GameAssets.fs'), lines.join('\n'));

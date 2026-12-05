const paths = [
  ...['button', 'corner', 'gold', 'health-bar', 'health-fill', 'hero-portrait', 'panel-frame-small']
    .map(id => 'games/assets/ui/' + id + '.png'),
  'games/assets/ui/rarity/small-common.png',
  ...['sword', 'armor', 'potion', 'ring'].map(id => 'games/assets/items/' + id + '.png'),
];
export const publicAssets = Object.freeze(paths);
const allowed = new Set(publicAssets.map(path => '../' + path));

export function resolvePublicAsset(reference) {
  return allowed.has(reference) ? new URL(reference, import.meta.url).href : null;
}

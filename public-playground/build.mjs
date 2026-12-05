import { copyFile, mkdir } from 'node:fs/promises';
import { dirname, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

export const publicFiles = new Map([
  ['index.html', 'public-playground/index.html'],
  ...[
    'public-playground/app.mjs', 'public-playground/compile-worker.mjs',
    'public-playground/preview.mjs', 'public-playground/style.css',
    'public-dsl/compiler.mjs', 'public-dsl/examples/hud.morph', 'public-dsl/examples/inventory.morph',
    'runtimes/threejs/builder.js', 'runtimes/threejs/bindings.js', 'runtimes/threejs/uil-loader.js',
    'runtimes/threejs/vendor/three.module.min.js', 'runtimes/threejs/vendor/LICENSE',
    'games/assets/PROVENANCE.md',
    ...['button', 'corner', 'gold', 'health-bar', 'health-fill', 'hero-portrait', 'panel-frame-small']
      .map(id => 'games/assets/ui/' + id + '.png'),
    'games/assets/ui/rarity/small-common.png',
    ...['sword', 'armor', 'potion', 'ring'].map(id => 'games/assets/items/' + id + '.png'),
  ].map(path => [path, path]),
]);

export async function buildPublicPlayground(directory) {
  for (const [target, entry] of publicFiles) {
    const destination = resolve(directory, target);
    await mkdir(dirname(destination), { recursive: true });
    await copyFile(new URL('../' + entry, import.meta.url), destination);
  }
}

if (process.argv[1] && pathToFileURL(process.argv[1]).href === import.meta.url) {
  const directory = fileURLToPath(new URL('../out/public-playground/', import.meta.url));
  await buildPublicPlayground(directory);
  console.log(directory);
}

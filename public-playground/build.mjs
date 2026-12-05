import { copyFile, lstat, mkdir, readdir, readFile, writeFile } from 'node:fs/promises';
import { dirname, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

import { responseHeaders } from './response-headers.mjs';

export const publicFiles = new Map([
  ['index.html', 'public-playground/index.html'],
  ...[
    'public-playground/app.mjs', 'public-playground/compile-worker.mjs',
    'public-playground/preview.mjs', 'public-playground/style.css',
    'public-dsl/compiler.mjs',
    'runtimes/threejs/builder.js', 'runtimes/threejs/bindings.js', 'runtimes/threejs/uil-loader.js',
    'runtimes/threejs/vendor/three.module.min.js', 'runtimes/threejs/vendor/LICENSE',
    'games/assets/PROVENANCE.md',
    ...['button', 'corner', 'gold', 'health-bar', 'health-fill', 'hero-portrait', 'panel-frame-small']
      .map(id => 'games/assets/ui/' + id + '.png'),
    'games/assets/ui/rarity/small-common.png',
    ...['sword', 'armor', 'potion', 'ring'].map(id => 'games/assets/items/' + id + '.png'),
  ].map(path => [path, path]),
]);

const examplesPath = 'public-playground/examples.mjs';
const hostHeadersPath = '_headers';
const destinations = [...publicFiles.keys(), examplesPath, hostHeadersPath];
export const servedFiles = new Set([...publicFiles.keys(), examplesPath]);

async function verifyOutputEntries(directory, prefix = '') {
  for (const entry of await readdir(directory, { withFileTypes: true })) {
    const path = prefix + entry.name;
    if (entry.isDirectory() && destinations.some(target => target.startsWith(path + '/'))) {
      await verifyOutputEntries(resolve(directory, entry.name), path + '/');
    } else if (!entry.isFile() || !destinations.includes(path)) {
      throw new Error('Unexpected output entry: ' + path);
    }
  }
}

export async function buildPublicPlayground(directory) {
  await mkdir(directory, { recursive: true });
  if (!(await lstat(directory)).isDirectory()) throw new Error('Output must be a directory');
  await verifyOutputEntries(directory);
  for (const [target, entry] of publicFiles) {
    const destination = resolve(directory, target);
    await mkdir(dirname(destination), { recursive: true });
    await copyFile(new URL('../' + entry, import.meta.url), destination);
  }
  const examples = await Promise.all(['hud', 'inventory'].map(async name => [
    name, await readFile(new URL('../public-dsl/examples/' + name + '.morph', import.meta.url), 'utf8'),
  ]));
  await writeFile(resolve(directory, examplesPath), 'export default new Map(' + JSON.stringify(examples) + ');\n');
  await writeFile(resolve(directory, hostHeadersPath),
    '/*\n' + Object.entries(responseHeaders).map(([key, value]) => '  ' + key + ': ' + value + '\n').join(''));
}

if (process.argv[1] && pathToFileURL(process.argv[1]).href === import.meta.url) {
  const directory = fileURLToPath(new URL('../out/public-playground/', import.meta.url));
  await buildPublicPlayground(directory);
  console.log(directory);
}

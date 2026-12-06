import { copyFile, lstat, mkdir, readdir, readFile, writeFile } from 'node:fs/promises';
import { dirname, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

import { responseHeaders } from './response-headers.mjs';
import { publicAssets } from './asset-policy.mjs';

const publicFiles = new Map([
  ['index.html', 'public-playground/index.html'],
  ...[
    'public-playground/app.mjs', 'public-playground/compile-worker.mjs',
    'public-playground/preview.mjs', 'public-playground/style.css',
    'public-playground/asset-policy.mjs', 'public-playground/limits.mjs',
    'public-dsl/compiler.mjs',
    'runtimes/threejs/builder.js', 'runtimes/threejs/bindings.js', 'runtimes/threejs/binding-analysis.js', 'runtimes/threejs/uil-loader.js',
    'runtimes/threejs/vendor/three.module.min.js', 'runtimes/threejs/vendor/LICENSE',
    ...publicAssets,
  ].map(path => [path, path]),
]);

const examplesPath = 'public-playground/examples.mjs';
const hostHeadersPath = '_headers';
const creditsPath = 'asset-credits.txt';
export const servedFiles = new Set([...publicFiles.keys(), examplesPath, creditsPath]);
const destinations = [...servedFiles, hostHeadersPath];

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
  for (const path of publicAssets) {
    const bytes = await readFile(new URL('../' + path, import.meta.url));
    if (bytes.length < 33 || bytes.length > 131072 || !bytes.subarray(0, 8).equals(pngSignature)
        || bytes.toString('ascii', 12, 16) !== 'IHDR'
        || [bytes.readUInt32BE(16), bytes.readUInt32BE(20)].some(size => size < 1 || size > 512)) {
      throw new Error('PNG exceeds public asset bounds: ' + path);
    }
  }
  for (const [target, entry] of publicFiles) {
    const destination = resolve(directory, target);
    await mkdir(dirname(destination), { recursive: true });
    await copyFile(new URL('../' + entry, import.meta.url), destination);
  }
  const examples = await Promise.all(['hud', 'inventory'].map(async name => [
    name, await readFile(new URL('../public-dsl/examples/' + name + '.morph', import.meta.url), 'utf8'),
  ]));
  await writeFile(resolve(directory, examplesPath), 'export default new Map(' + JSON.stringify(examples) + ');\n');
  await writeFile(resolve(directory, creditsPath),
    'MorphUI 데모 PNG는 OpenAI 이미지 생성 모델의 결과를 게임 UI에 맞게 편집한 에셋이다.\n');
  await writeFile(resolve(directory, hostHeadersPath),
    '/*\n' + Object.entries(responseHeaders).map(([key, value]) => '  ' + key + ': ' + value + '\n').join(''));
}

const pngSignature = Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]);

if (process.argv[1] && pathToFileURL(process.argv[1]).href === import.meta.url) {
  const directory = fileURLToPath(new URL('../out/public-playground/', import.meta.url));
  await buildPublicPlayground(directory);
  console.log(directory);
}


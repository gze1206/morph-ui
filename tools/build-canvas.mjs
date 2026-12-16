import { build } from '../public-playground/node_modules/esbuild/lib/main.js';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { copyFile, mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../', import.meta.url));
const output = resolve(process.argv[2] ?? 'out/canvas');
await mkdir(output, { recursive: true });
await build({ entryPoints: [resolve(root, 'runtimes/canvas/index.mjs')], outfile: resolve(output, 'morph-canvas.mjs'), bundle: true, format: 'esm', platform: 'browser', target: 'es2022', legalComments: 'none' });
for (const name of ['LICENSE', 'LICENSE-CAFFEINEWARE', 'NOTICE']) await copyFile(resolve(root, name), resolve(output, name));
const files = {};
for (const name of ['morph-canvas.mjs', 'LICENSE', 'LICENSE-CAFFEINEWARE', 'NOTICE']) files[name] = createHash('sha256').update(await readFile(resolve(output, name))).digest('hex');
const revision = execFileSync('git', ['rev-parse', 'HEAD'], { cwd: root, encoding: 'utf8' }).trim();
const changes = execFileSync('git', ['status', '--porcelain', '--untracked-files=all', '--', 'runtimes/canvas', 'runtimes/threejs/uil-loader.js', 'tools/build-canvas.mjs', 'public-playground/package-lock.json', 'LICENSE', 'LICENSE-CAFFEINEWARE', 'NOTICE'], { cwd: root, encoding: 'utf8' });
await writeFile(resolve(output, 'manifest.json'), JSON.stringify({ revision, dirty: Boolean(changes.trim()), algorithm: 'sha256', files }, null, 2) + '\n');

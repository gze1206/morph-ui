import { build } from '../public-playground/node_modules/esbuild/lib/main.js';
import { mkdir, copyFile } from 'node:fs/promises';
import { resolve } from 'node:path';
const out = resolve(process.argv[2] ?? 'out/babylon-hud');
await mkdir(out, {recursive:true});
await build({entryPoints:['examples/babylon-hud/main.mjs'], outfile:resolve(out,'main.mjs'), bundle:true, format:'esm', platform:'browser', target:'es2022', loader:{'.morph':'text'}, nodePaths:[resolve('public-playground/node_modules')]});
await copyFile('examples/babylon-hud/index.html', resolve(out,'index.html'));

await Promise.all(['LICENSE', 'LICENSE-CAFFEINEWARE', 'NOTICE'].map(name => copyFile(name, resolve(out, name))));
await copyFile('public-playground/node_modules/@babylonjs/core/license.md', resolve(out, 'BABYLON-LICENSE.md'));

await build({entryPoints:['examples/babylon-hud/direct.mjs'], outfile:resolve(out,'direct.mjs'), bundle:true, format:'esm', platform:'browser', target:'es2022', nodePaths:[resolve('public-playground/node_modules')]});
await copyFile('examples/babylon-hud/direct.html', resolve(out,'direct.html'));
await copyFile('public-playground/node_modules/@babylonjs/gui/license.md', resolve(out, 'BABYLON-GUI-LICENSE.md'));

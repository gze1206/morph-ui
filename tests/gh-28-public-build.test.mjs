import {test} from 'node:test';
import assert from 'node:assert/strict';
import {mkdtemp,readFile,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {buildPublicPlayground} from '../public-playground/build.mjs';

test('GH-28 AC-3 public build contains the binding analysis dependency', async () => {
  const dir = await mkdtemp(join(tmpdir(),'gh28-public-'));
  try {
    await buildPublicPlayground(dir);
    const source = await readFile(join(dir,'runtimes/threejs/binding-analysis.js'),'utf8');
    assert.match(source,/validatedBindingAnalysis/);
  } finally { await rm(dir,{recursive:true,force:true}); }
});

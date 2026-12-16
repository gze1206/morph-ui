import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import {lstatSync,mkdirSync,readFileSync,readdirSync} from 'node:fs';
import {dirname,join,relative,resolve,sep} from 'node:path';
import {fileURLToPath} from 'node:url';

const referenceDir=resolve(dirname(fileURLToPath(import.meta.url)),'../tests/fixtures/measurement-host/js-reference');
const manifestPin='c5ae3cd7dd5938cdc73500f40b74c230d5f98bd0699c775ea961ca0ac43dd03a';
const packagePin='fa648e5442796d4160c68dcfc3914ed5224f147852264993e6376e29f0228238';
const digest=bytes=>createHash('sha256').update(bytes).digest('hex');

// GH-164 AC-2: only extract the reviewed snapshot into an empty directory.
export function restoreReference(destination, source = referenceDir, {afterVerified = () => {}} = {}) {
  const root=resolve(destination),stat=lstatSync(root);
  if(!stat.isDirectory()||stat.isSymbolicLink()||readdirSync(root).length)throw new Error('Reference destination must be an empty directory');
  const manifestBytes=readFileSync(join(source,'manifest.json'));
  if(digest(manifestBytes)!==manifestPin)throw new Error('Reference manifest hash mismatch');
  const manifest=JSON.parse(manifestBytes);
  const archive=join(source,'ec20b5d.tar.gz'),bytes=readFileSync(archive);
  if(digest(bytes)!==manifest.archiveSha256)throw new Error('Reference archive hash mismatch');
  afterVerified('ec20b5d.tar.gz');
  execFileSync('tar',['-xzf','-','-C',root],{timeout:30000,stdio:'pipe',input:bytes});
  const expected=new Map(manifest.files.map(file=>[file.path,file]));
  if(expected.size!==manifest.files.length)throw new Error('Duplicate reference path');
  let count=0;
  const visit=directory=>{for(const name of readdirSync(directory)){
    const file=join(directory,name),entry=lstatSync(file);
    if(entry.isSymbolicLink())throw new Error('Reference link rejected');
    if(entry.isDirectory()){visit(file);continue;}
    if(!entry.isFile())throw new Error('Reference non-file rejected');
    const key=relative(root,file).split(sep).join('/'),item=expected.get(key);
    if(!item||entry.size!==item.bytes||digest(readFileSync(file))!==item.sha256)throw new Error(`Reference file mismatch: ${key}`);
    count++;
  }};
  visit(root);
  if(count!==expected.size)throw new Error('Reference file missing');
  const packageArchive=join(source,'playwright-core-1.56.1.tgz');
  const packageBytes=readFileSync(packageArchive);
  if(digest(packageBytes)!==packagePin)throw new Error('Playwright package hash mismatch');
  afterVerified('playwright-core-1.56.1.tgz');
  const packageDir=join(root,'node_modules','playwright-core');mkdirSync(packageDir,{recursive:true});
  execFileSync('tar',['-xzf','-','--strip-components=1','-C',packageDir],{timeout:30000,stdio:'pipe',input:packageBytes});
  return manifest;
}

import {execFileSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {mkdtempSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {restoreReference} from './gh164-offline-reference.mjs';

// Verifies the snapshot against the public Git commit when that commit is available locally.
const commit='ec20b5d7cb738023378ae888cb223276e56ba537';
const root=mkdtempSync(join(tmpdir(),'gh164-commit-check-'));
try {
 const manifest=restoreReference(root);
 const tree=execFileSync('git',['ls-tree','-r','-z',commit],{maxBuffer:16*1024*1024}).toString('utf8');
 const blobs=new Map(tree.split('\0').filter(Boolean).map(line=>{const tab=line.indexOf('\t');return [line.slice(tab+1),line.slice(0,tab).split(' ')[2]];}));
 for(const item of manifest.files){
  const bytes=readFileSync(join(root,...item.path.split('/'))),header=Buffer.from(`blob ${bytes.length}\0`);
  const actual=createHash('sha1').update(header).update(bytes).digest('hex');
  if(blobs.get(item.path)!==actual)throw new Error(`Git blob mismatch: ${item.path}`);
 }
 console.log(`verified ${manifest.files.length} files against ${commit}`);
} finally {rmSync(root,{recursive:true,force:true});}

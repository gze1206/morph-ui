import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync, writeFileSync, rmSync} from 'node:fs';
import {tmpdir, userInfo} from 'node:os';
import {join, relative, resolve} from 'node:path';

const root=resolve('.'), dll=process.env.MORPH_PUBLIC_DLL || 'tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';
const js=(...files)=>spawnSync(process.execPath,['tools/check-gh51-public.mjs',...files],{cwd:root,encoding:'utf8',timeout:30000});
const fs=(...files)=>spawnSync('dotnet',[dll,'public-check-files',...files],{cwd:root,encoding:'utf8',timeout:30000});
const compare=(files)=>{const a=js(...files),b=fs(...files);assert.equal(b.error,undefined);assert.equal(b.status,a.status);assert.equal(b.stdout,a.stdout);assert.equal(b.stderr,a.stderr);};
const rejected=(result,error)=>{assert.equal(result.error,undefined);assert.equal(result.status,1);assert.equal(result.stdout,'');assert.equal(result.stderr,error+'\n');};

// GH-164 AC-2: compare the real JS CLI, including escaping, encodings and multiple files.
test('GH-164 AC-2 supported relative inputs match JS stdout stderr and exit',()=>{
  const dir=mkdtempSync(join(root,'public-check-test-'));
  try {
    const texts=['public data','/home/someone/secret',String.raw`C:\\Users\\someone\\private`,String.raw`C:\u005cUsers\u005csomeone`, '%2Fhome%2Fsomeone%2Ffile',JSON.stringify({value:Buffer.from('/home/someone/private').toString('base64')}), JSON.stringify({value:Buffer.from('C:\\Users\\someone\\private','utf16le').toString('base64')}),'/home/a /Users/b C:\\Users\\c','%E0%A4%A', '\ufeffpublic', 'public 한글'];
    const files=texts.map((text,i)=>{const file=join(dir,`${i}.txt`);writeFileSync(file,text);return relative(root,file);});
    for(const file of files) compare([file]);
    compare([files[0],files[1],files[5]]);
  } finally {rmSync(dir,{recursive:true,force:true});}
});

test('GH-164 AC-2 absolute paths never expose the user profile',()=>{
  const dir=mkdtempSync(join(root,'public-check-test-'));
  try {
    const path=join(dir,'private.txt');writeFileSync(path,'/home/someone/private');
    const reference=js(relative(root,path)), actual=fs(path);
    assert.equal(actual.status,reference.status);assert.equal(actual.stdout,reference.stdout);assert.equal(actual.stderr,reference.stderr);
    assert.ok(!actual.stdout.includes(root));assert.ok(!actual.stderr.includes(root));
    const name=userInfo().username;
    if(name.length>1 && !/[\\/:*?"<>|]/.test(name)){
      const privateName=join(dir,name);writeFileSync(privateName,'/home/someone/private');
      rejected(fs(privateName),'invalid-input');
    }
  } finally {rmSync(dir,{recursive:true,force:true});}
});

test('GH-164 AC-2 differing input errors are explicit and private',()=>{
  const dir=mkdtempSync(join(root,'public-check-test-')), outside=mkdtempSync(join(tmpdir(),'public-check-outside-'));
  try {
    const none=js(); assert.equal(none.status,1);assert.equal(none.stdout,'');assert.match(none.stderr,/Usage: node tools\/check-gh51-public/);rejected(fs(),'invalid-operation');
    const missing=relative(root,join(dir,'missing')); const jsmissing=js(missing);assert.equal(jsmissing.status,1);assert.equal(jsmissing.stdout,'');assert.match(jsmissing.stderr,/ENOENT/);rejected(fs(missing),'invalid-raw-file');
    const target=join(outside,'private.txt');writeFileSync(target,'/home/someone/private');const legacy=js(target);assert.equal(legacy.status,1);assert.match(legacy.stdout,/private path finding/);rejected(fs(target),'invalid-input');rejected(fs(relative(root,target)),'invalid-input');
    const unsupported=relative(root,join(dir,'unicode'));for(const text of ['public İ',String.raw`public \u0130`,'%C4%B0',JSON.stringify({x:Buffer.from('public İ data').toString('base64')})]){writeFileSync(join(root,unsupported),text);const jsUnicode=js(unsupported);assert.equal(jsUnicode.status,0);assert.equal(jsUnicode.stdout,'1 file(s) checked: no private paths\n');assert.equal(jsUnicode.stderr,'');rejected(fs(unsupported),'invalid-input');}
    const large=relative(root,join(dir,'large'));writeFileSync(join(root,large),Buffer.alloc(16*1024*1024,32));compare([large]);writeFileSync(join(root,large),Buffer.alloc(16*1024*1024+1,32));const jsLarge=js(large);assert.equal(jsLarge.status,0);assert.equal(jsLarge.stdout,'1 file(s) checked: no private paths\n');assert.equal(jsLarge.stderr,'');rejected(fs(large),'raw-too-large');
    const separator=join(dir,'bad\u2028name');writeFileSync(separator,'/home/someone/private');rejected(fs(separator),'invalid-input');
    if(process.platform!=='win32'){const control=join(dir,'bad\nname');writeFileSync(control,'/home/someone/private');rejected(fs(control),'invalid-input');}
  } finally {rmSync(dir,{recursive:true,force:true});rmSync(outside,{recursive:true,force:true});}
});

// GH-164 AC-2: Windows drive separators and UNC arguments must not reveal absolute paths.
test('GH-164 AC-2 Windows drive and UNC file arguments remain private', {skip:process.platform!=='win32'},()=>{
  const dir=mkdtempSync(join(root,'public-check-test-'));
  try {
    const path=join(dir,'private.txt');writeFileSync(path,'/home/someone/private');
    const reference=js(relative(root,path));
    for(const argument of [path,path.replaceAll('\\','/')]){
      const actual=fs(argument);
      assert.equal(actual.status,reference.status);assert.equal(actual.stdout,reference.stdout);assert.equal(actual.stderr,reference.stderr);
      assert.ok(!actual.stdout.includes(root));assert.ok(!actual.stderr.includes(root));
    }
    const missing=join(dir,'missing.txt');
    for(const argument of [missing,missing.replaceAll('\\','/')]) rejected(fs(argument),'invalid-raw-file');
    const drive=root.slice(0,2), outside=`${drive}\\morph-public-outside-does-not-exist\\private.txt`;
    for(const argument of [outside,outside.replaceAll('\\','/'),String.raw`\\invalid.invalid\share\private.txt`,String.raw`//invalid.invalid/share/private.txt`]) rejected(fs(argument),'invalid-input');
  } finally {rmSync(dir,{recursive:true,force:true});}
});

// GH-164 AC-2: a backslash in a Unix filename is not a directory separator.
test('GH-164 AC-2 Unix backslash filename remains a filename', {skip:process.platform==='win32'},()=>{
  const dir=mkdtempSync(join(root,'public-check-test-'));
  try {const file=join(dir,String.raw`back\slash.txt`);writeFileSync(file,'/home/someone/private');compare([relative(root,file)]);}
  finally {rmSync(dir,{recursive:true,force:true});}
});

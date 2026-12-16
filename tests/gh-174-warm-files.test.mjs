import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {mkdtempSync,writeFileSync,readFileSync,rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {spawnSync} from 'node:child_process';
import {readGh51WarmPilotBlocks} from '../tools/gh51-warm-pilot.mjs';

const sha=bytes=>createHash('sha256').update(bytes).digest('hex');
const host=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-files'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});

test('GH-174 checks duplicate keys against earlier files, not the same manifest item',async()=>{
  const root=mkdtempSync(join(tmpdir(),'gh174-duplicate-'));
  try{
    const planBytes=Buffer.from('{"groups":[]}'),planId=sha(planBytes),runId='r';
    const path=join(root,'shared.json'),second=join(root,'second.json'),different=join(root,'different.json');
    const evidence=Buffer.from(JSON.stringify({blockIndex:0,runId,freeze:{planId},start:{planId},pilot:true,processRecords:[]}));
    writeFileSync(path,evidence);writeFileSync(second,evidence);writeFileSync(different,'different');
    const hash=sha(evidence),entry={path,sha256:hash,processes:{path,sha256:hash}};
    const cases=[
      ['same path in one item',[entry],true],
      ['equivalent paths in one item',[{...entry,processes:{...entry.processes,path:`${root}/./shared.json`}}],true],
      ['same item repeated',[entry,entry],false],
      ['earlier path reused as evidence',[entry,{path:different,sha256:sha(Buffer.from('different')),processes:{path,sha256:hash}}],false],
      ['earlier raw hash reused by distinct files',[entry,{path:second,sha256:hash,processes:{path:second,sha256:hash}}],false]
    ];
    for(const [label,files,accepted] of cases){
      let expected,failed=false;try{expected=await readGh51WarmPilotBlocks({planBytes,runId,files});}catch{failed=true;}
      assert.equal(failed,!accepted,`${label} JS`);
      const actual=host({planBase64:planBytes.toString('base64'),runId,files});
      if(accepted){assert.equal(actual.status,0,`${label}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n',label);}
      else{assert.equal(actual.status,1,label);assert.equal(actual.stderr.trim(),'invalid-input',label);}
    }
  }finally{rmSync(root,{recursive:true,force:true});}
});

test('GH-174 scans all manifest duplicates before opening missing files',async()=>{
  const root=mkdtempSync(join(tmpdir(),'gh174-priority-'));
  try{
    const planBytes=Buffer.from('{"groups":[]}'),runId='r',missing=join(root,'missing'),missing2=join(root,'missing2');
    const entry={path:missing,sha256:'a'.repeat(64),processes:{path:missing2,sha256:'b'.repeat(64)}};
    for(const [label,files,pattern,code] of [
      ['duplicate missing',[entry,entry],/Duplicate block file/,'invalid-input'],
      ['single missing',[entry],/ENOENT/,'invalid-raw-file'],
      ['duplicate absent hash',[{path:missing},{path:missing2}],/Duplicate block file/,'invalid-input']
    ]){
      await assert.rejects(readGh51WarmPilotBlocks({planBytes,runId,files}),pattern,label);
      const actual=host({planBase64:planBytes.toString('base64'),runId,files});assert.equal(actual.status,1,label);assert.equal(actual.stderr,code+'\n',label);assert.equal(actual.stdout,'',label);
    }
  }finally{rmSync(root,{recursive:true,force:true});}
});

test('GH-174 warm files match the actual JS reader across evidence and process states',async()=>{
  const root=mkdtempSync(join(tmpdir(),'gh174-files-'));
  try{
    const planBytes=Buffer.from(JSON.stringify({groups:['off','on','manual','\ud800','\udc00']})),planId=sha(planBytes),runId='test-run';
    const build=(block,change)=>{
      const raw=join(root,`b${block}.jsonl`),ep=raw+'.processes.json',rawBytes=Buffer.from(`raw ${block}\n`);
      const evidence={blockIndex:block,runId,freeze:{planId},start:{planId},pilot:true,processesComplete:true,isolationAfter:'unchanged',fixed:{applied:true,after:{source:'clean',inputs:'unchanged',external:'unchanged'}},registration:{authenticated:true},processRecords:[{group:'off',status:'ok',stdoutBase64:Buffer.from('{"metrics":{"frame":1}}').toString('base64')},{group:'on',status:'ok',stdoutBase64:Buffer.from('{"v":2}').toString('base64')}]};
      change?.(evidence);const bytes=Buffer.from(JSON.stringify(evidence));writeFileSync(raw,rawBytes);writeFileSync(ep,bytes);
      return {path:raw,sha256:sha(rawBytes),processes:{path:ep,sha256:sha(bytes)}};
    };
    const compare=async(files,label)=>{
      let expected,failed=false;try{expected=await readGh51WarmPilotBlocks({planBytes,runId,files});}catch{failed=true;}
      const actual=host({planBase64:planBytes.toString('base64'),runId,files});
      if(failed)assert.notEqual(actual.status,0,label);else{assert.equal(actual.status,0,`${label}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n',label);}
    };
    const first=build(0),second=build(1);for(const files of [[first,second],[second,first],[first],[first,first],[]])await compare(files,JSON.stringify(files));
    for(const [name,change] of [
      ['not pilot',e=>delete e.pilot],['not complete',e=>e.processesComplete=false],['dirty source',e=>e.fixed.after.source='dirty'],['unauthenticated',e=>e.registration.authenticated=false],
      ['not run',e=>e.processRecords[0].status='not-run'],['invalid json',e=>e.processRecords[0].stdoutBase64=Buffer.from('{').toString('base64')],
      ['missing output',e=>delete e.processRecords[0].stdoutBase64],['unmatched group',e=>e.processRecords[0].group='unknown'],
      ['surrogate group',e=>e.processRecords[0].group='\ud800'],['numeric json',e=>e.processRecords[0].stdoutBase64=Buffer.from('42').toString('base64')],
      ['unpadded base64',e=>e.processRecords[0].stdoutBase64=Buffer.from('{"x":9}').toString('base64').replace(/=+$/,'')],
      ['whitespace base64',e=>e.processRecords[0].stdoutBase64='ey J4I jo5f Q=='],
      ['escaped duplicate key',e=>e.processRecords[0].stdoutBase64=Buffer.from('{"x":1,"\\u0078":2}').toString('base64')],
      ['repeated group',e=>e.processRecords.push({...e.processRecords[0],stdoutBase64:Buffer.from('{"other":1}').toString('base64')})],
      ['wrong run',e=>e.runId='wrong'],['wrong block',e=>e.blockIndex=0.5],['absent freeze',e=>delete e.freeze]
    ])await compare([build(3,change)],name);
    for(const value of [null,false,true,0,-0,1e21,1e-7,'',[],{}, {toString:null},['x']]){
      for(const key of ['isolationAfter','processesComplete','pilot'])await compare([build(3,e=>{e[key]=value;})],`${key}/${JSON.stringify(value)}`);
      await compare([build(3,e=>{e.fixed.after.source=value;})],`source/${JSON.stringify(value)}`);
    }
    const ok=build(4);for(const file of [{...ok,sha256:'f'.repeat(64)},{...ok,processes:{...ok.processes,sha256:'f'.repeat(64)}},{...ok,processes:{}},{...ok,path:join(root,'missing')}])await compare([file],'bad file');
    const duplicate=build(5);const evidencePath=duplicate.processes.path;
    const duplicateBytes=Buffer.from(readFileSync(evidencePath,'utf8').replace('"pilot":true','"pilot":false,"pi\\u006cot":true').replace('{','{"\\ud800":1,'));
    writeFileSync(evidencePath,duplicateBytes);duplicate.processes.sha256=sha(duplicateBytes);await compare([duplicate],'escaped duplicate and surrogate key');
  } finally {rmSync(root,{recursive:true,force:true});}
});

test('GH-174 file-size limit rejects only over 16 MiB and JS accepts both',async()=>{
  const root=mkdtempSync(join(tmpdir(),'gh174-size-'));
  try{
    const planBytes=Buffer.from('{"groups":[]}'),planId=sha(planBytes),runId='r',raw=join(root,'raw'),ep=join(root,'evidence');
    const evidenceBytes=Buffer.from(JSON.stringify({blockIndex:0,runId,freeze:{planId},start:{planId},pilot:true,processRecords:[]}));writeFileSync(ep,evidenceBytes);
    for(const size of [16*1024*1024,16*1024*1024+1]){
      const rawBytes=Buffer.alloc(size,120);writeFileSync(raw,rawBytes);const files=[{path:raw,sha256:sha(rawBytes),processes:{path:ep,sha256:sha(evidenceBytes)}}];
      const expected=await readGh51WarmPilotBlocks({planBytes,runId,files});const actual=host({planBase64:planBytes.toString('base64'),runId,files});
      if(size===16*1024*1024){assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');}
      else{assert.equal(actual.status,1);assert.equal(actual.stderr.trim(),'raw-too-large');}
    }
  }finally{rmSync(root,{recursive:true,force:true});}
});

test('GH-174 explicitly rejects JS Buffer-shaped stdout and excessive nesting',async()=>{
  const root=mkdtempSync(join(tmpdir(),'gh174-limits-'));
  try{
    const planBytes=Buffer.from('{"groups":["off"]}'),planId=sha(planBytes),runId='r',raw=join(root,'raw'),ep=join(root,'evidence');writeFileSync(raw,'x');
    for(const [label,change,code] of [
      ['byte array',e=>e.processRecords[0].stdoutBase64=[123,125],'invalid-input'],
      ['Buffer object',e=>e.processRecords[0].stdoutBase64={type:'Buffer',data:[123,125]},'invalid-input'],
      ['nested evidence',e=>{let value=null;for(let i=0;i<256;i++)value=[value];e.extra=value;},'depth-limit']
    ]){
      const evidence={blockIndex:0,runId,freeze:{planId},start:{planId},pilot:true,processRecords:[{group:'off',status:'ok',stdoutBase64:'e30='}]};change(evidence);
      const evidenceBytes=Buffer.from(JSON.stringify(evidence));writeFileSync(ep,evidenceBytes);
      const files=[{path:raw,sha256:sha(Buffer.from('x')),processes:{path:ep,sha256:sha(evidenceBytes)}}];
      const js=await readGh51WarmPilotBlocks({planBytes,runId,files});assert.ok(Array.isArray(js),label);
      const actual=host({planBase64:planBytes.toString('base64'),runId,files});assert.equal(actual.status,1,label);assert.equal(actual.stderr.trim(),code,label);
    }
  }finally{rmSync(root,{recursive:true,force:true});}
});

test('GH-194 real warm file paths with lone surrogate names are compared with JS',async()=>{
  const root=mkdtempSync(join(tmpdir(),'gh194-path-'));
  try{
    const planBytes=Buffer.from('{"groups":["off"]}'),planId=sha(planBytes),runId='r';
    for(const surrogate of ['\ud800','\udc00'])for(const target of ['raw','evidence'])for(const present of [true,false]){
      const raw=join(root,`raw-${target}-${target==='raw'?surrogate:'normal'}`),ep=join(root,`evidence-${target}-${target==='evidence'?surrogate:'normal'}`);
      const evidence=Buffer.from(JSON.stringify({blockIndex:0,runId,freeze:{planId},start:{planId},pilot:true,processRecords:[]})),rawBytes=Buffer.from('raw');
      if(present||target!=='raw')writeFileSync(raw,rawBytes);if(present||target!=='evidence')writeFileSync(ep,evidence);
      const files=[{path:raw,sha256:sha(rawBytes),processes:{path:ep,sha256:sha(evidence)}}];
      let expected,failed=false;try{expected=await readGh51WarmPilotBlocks({planBytes,runId,files});}catch{failed=true;}
      const actual=host({planBase64:planBytes.toString('base64'),runId,files});
      if(failed)assert.notEqual(actual.status,0);else{assert.equal(actual.status,0,`${target}/${JSON.stringify(surrogate)}: ${actual.stderr}`);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');}
      rmSync(raw,{force:true});rmSync(ep,{force:true});
    }
  }finally{rmSync(root,{recursive:true,force:true});}
});

test('GH-174 archived warm files and their order match the JS reader',async()=>{
  for(const [runId,planName] of [['pilot-20261212w','pilot-2026-12-12-warm'],['pilot-20261212w60','pilot-2026-12-12-warm60']]){
    const planBytes=readFileSync(`docs/benchmarks/gh-51/${planName}.json`);
    const files=[0,1].map(block=>{const path=`docs/benchmarks/gh-51/${runId}/block-${block}.jsonl`,processPath=path+'.processes.json';return {path,sha256:sha(readFileSync(path)),processes:{path:processPath,sha256:sha(readFileSync(processPath))}};});
    for(const order of [files,[...files].reverse()]){
      const expected=await readGh51WarmPilotBlocks({planBytes,runId,files:order});
      const actual=host({planBase64:planBytes.toString('base64'),runId,files:order});
      assert.equal(actual.status,0,actual.stderr);assert.equal(actual.stdout,JSON.stringify(expected)+'\n');
    }
  }
});

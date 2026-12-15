import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {summarizeGh51WarmPilot,gh51WarmPilotRules} from '../tools/gh51-warm-pilot.mjs';
import {summarizeGh51Run,gh51BlockProblems} from '../tools/gh51-summary.mjs';
import {readGh51RawSamples,writeGh51RawSamples,gh51BlockOrder} from '../tools/phase2-benchmark.mjs';
import {readFile,writeFile,mkdtemp,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {nearLimit} from './measurement-host-large-input.mjs';
const hash=value=>createHash('sha256').update(value).digest('hex');

// GH-194: multiplying nesting depth must not multiply work on a large leaf.
test('GH-194 deep tree construction scales independently of ancestor count',()=>{
  const host=process.env.MEASUREMENT_HOST_TEST_DLL??'tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll';
  const measure=depth=>{
    const input='{"extra":'+'{"k":'.repeat(depth)+'"'+'x'.repeat(8_000_000)+'"'+'}'.repeat(depth+1);
    const expected=JSON.stringify(gh51BlockProblems(JSON.parse(input)))+'\n';
    const times=[];
    for(let i=0;i<3;i++) {
      const start=performance.now();
      const actual=spawnSync('dotnet',[host,'block-problems'],{input,encoding:'utf8',timeout:30000});
      times.push(performance.now()-start);
      assert.equal(actual.status,0,`${actual.error?.code??''} ${actual.stderr}`);
      assert.equal(hash(actual.stdout),hash(expected));
    }
    return Math.min(...times);
  };
  const shallow=measure(16),deep=measure(128);
  console.log(`depth-scaling shallow_ms=${Math.round(shallow)} deep_ms=${Math.round(deep)} ratio=${(deep/shallow).toFixed(2)}`);
  assert.ok(deep/shallow<4,`depth 128/16 ratio ${(deep/shallow).toFixed(2)} must stay below 4`);
});

test('GH-194 container depth boundaries include empty containers',()=>{
  const make=(kind,count)=>{
    let value=kind==='array'?'[]':kind==='scalar'?'0':'{}';
    const wrappers=count-(kind==='scalar'?0:1);
    for(let i=0;i<wrappers;i++)value=kind==='array'||(kind==='mixed'&&i%2)?`[${value}]`:`{"x":${value}}`;
    return value;
  };
  for(const kind of ['object','array','mixed','scalar']) for(const count of [256,257]) {
    const raw=make(kind,count);
    assert.doesNotThrow(()=>JSON.parse(raw));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','stringify'],{input:raw,encoding:'utf8',timeout:10000});
    assert.equal(actual.status,count===256?0:1,`${kind}/${count}: ${actual.stderr}`);
    if(count===256)assert.equal(actual.stdout,JSON.stringify(JSON.parse(raw)));
    else assert.equal(actual.stderr.trim(),'depth-limit');
    const problems=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-problems'],{input:raw,encoding:'utf8',timeout:10000});
    assert.equal(problems.status,count===256?0:1,`block-problems/${kind}/${count}: ${problems.stderr}`);
    if(count===256)assert.equal(problems.stdout,JSON.stringify(gh51BlockProblems(JSON.parse(raw)))+'\n');
    else assert.equal(problems.stderr.trim(),'depth-limit');
  }
  const scalar=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','stringify'],{input:'true',encoding:'utf8',timeout:10000});
  assert.equal(scalar.status,0,scalar.stderr);assert.equal(scalar.stdout,JSON.stringify(JSON.parse('true')));
});

// GH-194: a large nested value must not be copied for every ancestor.
test('GH-194 near-limit deep object is processed within ten seconds',()=>{
  const input='{"extra":'+'{"k":'.repeat(253)+'"'+'x'.repeat(8_300_000)+'"'+'}'.repeat(254);
  const expected=gh51BlockProblems(JSON.parse(input));
  const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-problems'],{input,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024});
  assert.equal(actual.status,0,`${actual.error?.code??''} ${actual.stderr}`);
  assert.equal(hash(actual.stdout),hash(JSON.stringify(expected)+'\n'));
});

test('GH-194 near-limit nested evidence shapes match JS',()=>{
  for(const [shape,depth] of [['object-string',253],['object-string',254],['object-string',255],['empty-objects',255],['arrays',255]]) {
    const input=nearLimit({},shape,depth),started=performance.now();
    const expected=gh51BlockProblems(JSON.parse(input));
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-problems'],{input,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024});
    assert.equal(actual.status,0,`${shape}: ${actual.error?.code??''} ${actual.stderr}`);
    assert.equal(hash(actual.stdout),hash(JSON.stringify(expected)+'\n'));
    console.log(`block-problems shape=${shape} depth=${depth+1} bytes=${Buffer.byteLength(input)} elapsed_ms=${Math.round(performance.now()-started)}`);
  }
  const tooDeep=nearLimit({},'object-string',256);
  const rejected=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-problems'],{input:tooDeep,encoding:'utf8',timeout:10000});
  assert.equal(rejected.status,1);
  assert.equal(rejected.stderr.trim(),'depth-limit');
});

test('GH-194 wide numeric array remains bounded and matches JS',()=>{
  const input='{"extra":['+'0,'.repeat(999_999)+'0]}',started=performance.now();
  const expected=gh51BlockProblems(JSON.parse(input));
  const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-problems'],{input,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024});
  assert.equal(actual.status,0,`${actual.error?.code??''} ${actual.stderr}`);
  assert.equal(hash(actual.stdout),hash(JSON.stringify(expected)+'\n'));
  console.log(`block-problems shape=numeric-array bytes=${Buffer.byteLength(input)} elapsed_ms=${Math.round(performance.now()-started)}`);
});

test('GH-194 stdin rejects JSON exceeding 8 MiB',()=>{
  const atLimit='null'+' '.repeat(8*1024*1024-4);
  const accepted=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','stringify'],{input:atLimit,encoding:'utf8',timeout:30000,maxBuffer:32*1024*1024});
  assert.equal(accepted.status,0,accepted.stderr);
  assert.equal(accepted.stdout,'null');
  const input='null'+' '.repeat(8*1024*1024-3);
  const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','stringify'],{input,encoding:'utf8',timeout:30000,maxBuffer:32*1024*1024});
  assert.equal(actual.status,1);
  assert.equal(actual.stderr.trim(),'invalid-input');
});

test('GH-194 short-key working set survives 100 blocks and 200 guards',()=>{
 for(const [blockCount,keyCount] of [[40,250],[40,1000],[100,250],[100,1000]]) {
  const names=Array.from({length:keyCount},(_,i)=>`${String(i).padStart(3,'0')}${'x'.repeat(15)}`);
  const values=Object.fromEntries(names.map((name,i)=>[name,i+1]));
  const rules={...gh51WarmPilotRules,primary:names[0],guards:names.slice(1,201).map(metric=>({metric,statistic:'p50'})),warmupPolicy:1,tailIterations:1};
  const plan={groups:['off'],warmup:1,rules,summary:{attempts:blockCount,comparisons:[]}};
  const blocks=Array.from({length:blockCount},(_,block)=>({block,problems:[],outputs:{off:{warmup:1,warmupTrace:[values],metrics:values}}}));
  const input=JSON.stringify({plan,blocks}),summary=summarizeGh51WarmPilot({plan,blocks});
  for(const [operation,expected] of [['warm-settle',{iterations:summary.iterations,settle:summary.settle,warmup:summary.candidates.warmup}],['warm-report',summary],['warm-block-status',summary.blockStatus]]) {
    const started=performance.now();
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll',operation],{input,encoding:'utf8',timeout:30000,maxBuffer:32*1024*1024});
    assert.equal(actual.status,0,`${operation}: ${actual.error?.code??''} ${actual.stderr}`);
    assert.equal(hash(actual.stdout),hash(JSON.stringify(expected)+'\n'));
    console.log(`${operation} blocks=${blockCount} keys=${keyCount} bytes=${Buffer.byteLength(input)} elapsed_ms=${Math.round(performance.now()-started)}`);
    if(blockCount===40 && keyCount===250) for(const shape of ['object-string','empty-objects','arrays']) {
      const deep=nearLimit({plan,blocks},shape),deepStarted=performance.now();
      const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll',operation],{input:deep,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024});
      assert.equal(result.status,0,`${operation}/${shape}: ${result.error?.code??''} ${result.stderr}`);
      assert.equal(hash(result.stdout),hash(JSON.stringify(expected)+'\n'));
      console.log(`${operation} shape=${shape} bytes=${Buffer.byteLength(deep)} elapsed_ms=${Math.round(performance.now()-deepStarted)}`);
    }
  }
 }
});

// GH-194: repeated metric scans across more than 32 objects retain JS output.
test('GH-194 large warm working sets match JS within the limit',()=>{
  for(const [count,suffix] of [[125,490],[250,200],[250,0]]) {
    const names=Array.from({length:count},(_,i)=>`${String(i).padStart(3,'0')}${'x'.repeat(suffix)}`);
    const values=Object.fromEntries(names.map((name,i)=>[name,i+1]));
    const rules={...gh51WarmPilotRules,primary:names[0],guards:names.slice(1,41).map(metric=>({metric,statistic:'p50'})),warmupPolicy:1,tailIterations:1};
    const plan={groups:['off'],warmup:1,rules,summary:{attempts:40,comparisons:[]}};
    const blocks=Array.from({length:40},(_,block)=>({block,problems:[],outputs:{off:{warmup:1,warmupTrace:[values],metrics:values}}}));
    const input=JSON.stringify({plan,blocks}),summary=summarizeGh51WarmPilot({plan,blocks});
    if(suffix)assert.ok(Buffer.byteLength(input)>4_000_000);
    else assert.ok(80*count*(96+names[0].length*2)>1024*1024+4*Buffer.byteLength(input),'short-key working set exceeds estimated cache budget');
    for(const [operation,expected] of [['warm-block-status',summary.blockStatus],['warm-settle',{iterations:summary.iterations,settle:summary.settle,warmup:summary.candidates.warmup}],['warm-report',summary]]) {
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll',operation],{input,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024});
      assert.equal(actual.status,0,`${operation}/${count}: ${actual.error?.code??''} ${actual.stderr}`);
      assert.equal(hash(actual.stdout),hash(JSON.stringify(expected)+'\n'),`${operation}/${count}`);
    }
  }
});

test('GH-194 large block evidence matches JS within the limit',()=>{
  for(const [blockCount,keyCount] of [[40,250],[40,1000],[100,250],[100,1000]]) {
    const fields=Object.fromEntries(Array.from({length:keyCount},(_,i)=>[`${String(i).padStart(3,'0')}${'x'.repeat(15)}`,i]));
    const evidence={processesComplete:true,isolationAfter:'unchanged',fixed:{applied:true,after:{source:'clean',inputs:'unchanged',external:'unchanged'}},registration:{authenticated:true},extra:Array.from({length:blockCount},()=>fields)};
    const input=JSON.stringify(evidence),started=performance.now();
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','block-problems'],{input,encoding:'utf8',timeout:30000,maxBuffer:32*1024*1024});
    assert.equal(actual.status,0,`${blockCount}/${keyCount}: ${actual.error?.code??''} ${actual.stderr}`);
    assert.equal(hash(actual.stdout),hash(JSON.stringify(gh51BlockProblems(evidence))+'\n'));
    console.log(`block-problems blocks=${blockCount} keys=${keyCount} bytes=${Buffer.byteLength(input)} elapsed_ms=${Math.round(performance.now()-started)}`);
  }
});

test('GH-194 large pilot evidence working sets match JS within the limit',async()=>{
  const tmp=await mkdtemp(join(tmpdir(),'morph-pilot-scale-'));
  try {
    const root='docs/benchmarks/gh-51/pilot-20261211';
    const plan=JSON.parse(await readFile('docs/benchmarks/gh-51/pilot-2026-12-11.json'));
    const runId='pilot-scale';
    const originalBytes=await readFile(`${root}/block-0.jsonl`),originalHeader=JSON.parse(originalBytes.toString('utf8').split('\n')[0]);
    const source=await readGh51RawSamples(`${root}/block-0.jsonl`,{planId:originalHeader.planId,runId:originalHeader.runId,sha256:hash(originalBytes)});
    const template=JSON.parse(await readFile(`${root}/block-0.jsonl.processes.json`));
    for(const [blockCount,count,suffix] of [[40,125,490],[40,250,490],[40,250,15],[40,1000,15],[100,250,15],[100,1000,15]]) {
      plan.summary.attempts=blockCount;
      const planBytes=Buffer.from(JSON.stringify(plan)),planId=hash(planBytes);
      const extra=Object.fromEntries(Array.from({length:count},(_,i)=>[`${String(i).padStart(3,'0')}${'x'.repeat(suffix)}`,i]));
      const files=[],blocks=[],header={planId,runId};
      for(let block=0;block<blockCount;block++) {
        const raw=join(tmp,`${blockCount}-${count}-${suffix}-${block}.jsonl`),evidencePath=`${raw}.processes.json`;
        const order=gh51BlockOrder(plan.groups,block),samples=source.samples.map(row=>({...row,block,order,position:order.indexOf(row.group)}));
        await writeGh51RawSamples(raw,header,samples);
        const evidence={...template,blockIndex:block,runId,freeze:{...template.freeze,planId},start:{...template.start,planId},extraA:extra};
        const evidenceBytes=Buffer.from(JSON.stringify(evidence));await writeFile(evidencePath,evidenceBytes);
        files.push({path:raw,sha256:hash(await readFile(raw)),processes:{path:evidencePath,sha256:hash(evidenceBytes)}});
        blocks.push({evidence,samples});
      }
      const input=JSON.stringify({header,plan,files,blocks});if(suffix===490)assert.ok(Buffer.byteLength(input)>4_000_000);
      const expected=await summarizeGh51Run({planBytes,runId,files});
      const started=performance.now();
      const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-report'],{input,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024});
      assert.equal(actual.status,0,`pilot-report/${count}: ${actual.error?.code??''} ${actual.stderr}`);
      assert.equal(hash(actual.stdout),hash(JSON.stringify(expected)+'\n'));
      console.log(`pilot-report blocks=${blockCount} keys=${count} bytes=${Buffer.byteLength(input)} elapsed_ms=${Math.round(performance.now()-started)}`);
      if(blockCount===40 && count===250 && suffix===15) for(const shape of ['object-string','empty-objects','arrays']) {
        const deep=nearLimit({header,plan,files,blocks},shape),deepStarted=performance.now();
        const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','pilot-report'],{input:deep,encoding:'utf8',timeout:10000,maxBuffer:32*1024*1024});
        assert.equal(result.status,0,`pilot-report/${shape}: ${result.error?.code??''} ${result.stderr}`);
        assert.equal(hash(result.stdout),hash(JSON.stringify(expected)+'\n'));
        console.log(`pilot-report shape=${shape} bytes=${Buffer.byteLength(deep)} elapsed_ms=${Math.round(performance.now()-deepStarted)}`);
      }
    }
  } finally {await rm(tmp,{recursive:true,force:true});}
});

import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {createHash} from 'node:crypto';
import {readFile} from 'node:fs/promises';
import {verifyGh51Registration} from '../tools/phase2-benchmark.mjs';
import {nearLimit} from './measurement-host-large-input.mjs';

// GH-164 AC-2: offline plan checks preserve the existing registration result bytes.
test('GH-164 AC-2 compares offline plan registration with JS', () => {
  const bytes=Buffer.from(JSON.stringify({name:'한글',values:[0,-0,1e-7],flag:true}));
  const planId=createHash('sha256').update(bytes).digest('hex'), commit='a'.repeat(40);
  const freeze={planId,commit,planUrl:`https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/plan.json`,recordUrl:'https://github.com/gze1206/morph-ui/pull/123#issuecomment-456',timestamp:'2026-01-01T00:00:00Z'};
  const start={planId,timestamp:'2026-01-01T00:00:01.000Z'};
  const cases=[{freeze,start},{freeze:{...freeze,planId:'0'.repeat(64)},start},
    {freeze:{...freeze,commit:'A'.repeat(40)},start}, {freeze:{...freeze,planUrl:freeze.planUrl+'?x=1'},start},
    {freeze:{...freeze,recordUrl:freeze.recordUrl.replace('123','0')},start},
    {freeze:{...freeze,timestamp:start.timestamp},start}, {freeze:start,start:freeze},
    ...[null,true,123].map(planId=>({freeze:{...freeze,planId},start}))];
  for(const item of cases) {
    let expected;try { expected=JSON.stringify(verifyGh51Registration(bytes,item.freeze,item.start))+'\n'; } catch { expected=null; }
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','offline-plan'],{input:JSON.stringify({planBase64:bytes.toString('base64'),...item}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,expected===null?1:0,actual.stderr);
    if(expected===null) assert.equal(actual.stderr.trim(),'invalid-input'); else assert.equal(actual.stdout,expected);
  }
  const fields=Object.fromEntries(Array.from({length:1000},(_,i)=>[`${String(i).padStart(3,'0')}${'x'.repeat(15)}`,i]));
  const large=JSON.stringify({planBase64:bytes.toString('base64'),freeze,start,extra:Array.from({length:100},()=>fields)});
  const started=performance.now();
  const largeResult=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','offline-plan'],{input:large,encoding:'utf8',timeout:30000,maxBuffer:32*1024*1024});
  assert.equal(largeResult.status,0,largeResult.stderr);
  assert.equal(largeResult.stdout,JSON.stringify(verifyGh51Registration(bytes,freeze,start))+'\n');
  console.log(`offline-plan bytes=${Buffer.byteLength(large)} elapsed_ms=${Math.round(performance.now()-started)}`);
  for(const shape of ['object-string','empty-objects','arrays']) {
    const deep=nearLimit({planBase64:bytes.toString('base64'),freeze,start},shape),deepStarted=performance.now();
    const result=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','offline-plan'],{input:deep,encoding:'utf8',timeout:10000});
    assert.equal(result.status,0,`${shape}: ${result.error?.code??''} ${result.stderr}`);
    assert.equal(result.stdout,JSON.stringify(verifyGh51Registration(bytes,freeze,start))+'\n');
    console.log(`offline-plan shape=${shape} bytes=${Buffer.byteLength(deep)} elapsed_ms=${Math.round(performance.now()-deepStarted)}`);
  }
});

// GH-164 AC-2: archived plans retain exact bytes and swapped plans are rejected.
test('GH-164 AC-2 compares archived offline plans and swapped inputs', async () => {
  const plans=[['pilot-2026-12-11','pilot-20261211'],['formal-2026-12-12','formal-20261212a'],['formal-2026-12-14','formal-20261214a'],['pilot-2026-12-12-policy60','pilot-20261212p'],['pilot-2026-12-12-warm','pilot-20261212w'],['pilot-2026-12-12-warm60','pilot-20261212w60']];
  const cases=[];
  for(const [plan,run] of plans) {
    const bytes=await readFile(`docs/benchmarks/gh-51/${plan}.json`);
    const freeze=JSON.parse(await readFile(`docs/benchmarks/gh-51/${run}/freeze.json`,'utf8'));
    const start=run.startsWith('formal')?JSON.parse(await readFile(`docs/benchmarks/gh-51/${run}/run.json`,'utf8')).start:JSON.parse(await readFile(`docs/benchmarks/gh-51/${run}/block-0.jsonl.processes.json`,'utf8')).start;
    cases.push({bytes,freeze,start});
  }
  for(const item of cases) {
    const expected=JSON.stringify(verifyGh51Registration(item.bytes,item.freeze,item.start))+'\n';
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','offline-plan'],{input:JSON.stringify({planBase64:item.bytes.toString('base64'),freeze:item.freeze,start:item.start}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);
    assert.equal(actual.stdout,expected);
  }
  assert.throws(()=>verifyGh51Registration(cases[1].bytes,cases[0].freeze,cases[0].start));
  const swapped=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','offline-plan'],{input:JSON.stringify({planBase64:cases[1].bytes.toString('base64'),freeze:cases[0].freeze,start:cases[0].start}),encoding:'utf8',timeout:30000});
  assert.equal(swapped.status,1);
  assert.equal(swapped.stderr.trim(),'invalid-input');
});

// GH-164 AC-2: both envelope and decoded plan have an exact depth limit.
test('GH-164 AC-2 enforces offline input and plan depth boundaries', () => {
  const commit='a'.repeat(40);
  for(const where of ['input','plan']) for(const [count,accepted] of [[255,true],[256,false]]) {
    let extra=null;for(let i=0;i<count;i++)extra=[extra];
    const bytes=Buffer.from(JSON.stringify(where==='plan'?{extra}:{name:'plan'}));
    const planId=createHash('sha256').update(bytes).digest('hex');
    const freeze={planId,commit,planUrl:`https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/plan.json`,recordUrl:'https://github.com/gze1206/morph-ui/pull/1#issuecomment-2',timestamp:'2026-01-01T00:00:00Z'};
    const start={planId,timestamp:'2026-01-01T00:00:01Z'};
    const expected=JSON.stringify(verifyGh51Registration(bytes,freeze,start))+'\n';
    const input={planBase64:bytes.toString('base64'),freeze,start,...(where==='input'?{extra}:{})};
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','offline-plan'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,accepted?0:1,`${where}/${count}: ${actual.stderr}`);
    if(accepted) assert.equal(actual.stdout,expected); else assert.equal(actual.stderr.trim(),'depth-limit');
  }
});

// GH-164 AC-2: JSON duplicate keys keep JS order and noncanonical URLs are rejected explicitly.
test('GH-164 AC-2 handles duplicate keys and documents strict URLs', () => {
  const bytes=Buffer.from('{"2":"two","a":1,"a":2,"0":"zero","text":"\\ud800"}');
  const planId=createHash('sha256').update(bytes).digest('hex'),commit='a'.repeat(40);
  const freeze={planId,commit,planUrl:`https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/plan.json`,recordUrl:'https://github.com/gze1206/morph-ui/pull/1#issuecomment-2',timestamp:'2026-01-01T00:00:00Z'};
  const start={planId,timestamp:'2026-01-01T00:00:01Z'};
  const run=freeze=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','offline-plan'],{input:JSON.stringify({planBase64:bytes.toString('base64'),freeze,start}),encoding:'utf8',timeout:30000});
  const actual=run(freeze);
  assert.equal(actual.status,0,actual.stderr);
  assert.equal(actual.stdout,JSON.stringify(verifyGh51Registration(bytes,freeze,start))+'\n');
  const upper={...freeze,planUrl:freeze.planUrl.replace('github.com','GITHUB.com')};
  assert.doesNotThrow(()=>verifyGh51Registration(bytes,upper,start));
  const strict=run(upper);
  assert.equal(strict.status,1);
  assert.equal(strict.stderr.trim(),'invalid-input');
});

test('GH-164 AC-2 compares URL and timestamp boundaries with JS', () => {
  const bytes=Buffer.from('{"name":"plan"}');
  const planId=createHash('sha256').update(bytes).digest('hex'),commit='a'.repeat(40);
  const freeze={planId,commit,planUrl:`https://github.com/gze1206/morph-ui/blob/${commit}/docs/benchmarks/gh-51/plan.json`,recordUrl:'https://github.com/gze1206/morph-ui/pull/1#issuecomment-2',timestamp:'2026-01-01T00:00:00Z'};
  const start={planId,timestamp:'2026-01-01T00:00:01Z'};
  const timestamps=['2026-01-01T23:59:60Z','2026-02-30T00:00:00Z','2026-01-01T24:00:00Z','2026-01-01T00:00:00+00:00','2026-01-01T00:00:00z','2026-01-01T00:00:00.1Z','2026-01-01T00:00:00.0000Z',' 2026-01-01T00:00:00Z','2026-01-01T00:00:00Z ','2026-01-01T00:00:00Z\0','２０２６-01-01T00:00:00Z','0000-01-01T00:00:00Z'];
  const urls=[freeze.planUrl.replace('github.com','github.com:443'),freeze.planUrl.replace('plan.json','x/../plan.json'),freeze.planUrl+'?',freeze.planUrl+'#',freeze.planUrl.replace('github.com','git\thub.com'),freeze.planUrl.replace('github.com','git\nhub.com'),freeze.planUrl.replace('/gze1206/','\\gze1206/'),freeze.planUrl.replace('plan.json','%61.json'),freeze.planUrl.replace('github.com','user@github.com'),freeze.planUrl.replace('gze1206','GZE1206')];
  const cases=[...timestamps.map(timestamp=>({freeze:{...freeze,timestamp}})),...urls.map(planUrl=>({freeze:{...freeze,planUrl}})),...['https://github.com/gze1206/morph-ui/pull/01#issuecomment-2','https://github.com/gze1206/morph-ui/pull/1/#issuecomment-2'].map(recordUrl=>({freeze:{...freeze,recordUrl}}))];
  for(const item of cases) {
    let expected; try { expected=JSON.stringify(verifyGh51Registration(bytes,item.freeze,start))+'\n'; } catch { expected=null; }
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','offline-plan'],{input:JSON.stringify({planBase64:bytes.toString('base64'),freeze:item.freeze,start}),encoding:'utf8',timeout:30000});
    if(actual.status===0) { assert.notEqual(expected,null,JSON.stringify(item)); assert.equal(actual.stdout,expected); }
    else { assert.equal(actual.status,1,JSON.stringify(item)); assert.equal(actual.stderr.trim(),'invalid-input',JSON.stringify(item)); }
  }
});

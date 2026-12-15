import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {isDeepStrictEqual} from 'node:util';
import {gh51WarmPilotPlanRules,summarizeGh51WarmPilot,formatGh51WarmPilotSummary} from '../tools/gh51-warm-pilot.mjs';

// GH-164 AC-6: assemble the already-checked warm CLI inputs with actual JS functions.
test('GH-164 AC-6 warm assembly matches JS report bytes', () => {
  const rules=gh51WarmPilotPlanRules();
  const plan={groups:['off','on'],warmup:60,rules,summary:{attempts:2,comparisons:[{baseline:'off',candidate:'on'}]}};
  const metric={'frame-ms':10,'prepare-ms':2,'first-draw-ms':3,'read-ms':0.1,'parse-ms':null};
  const output={warmup:60,warmupTrace:Array.from({length:60},()=>metric),metrics:metric};
  const blocks=[{block:1,problems:['failed'],outputs:{}},{block:0,problems:[],outputs:{off:output,on:output}}];
  const summarizer={commit:'a'.repeat(40),planCommit:'b'.repeat(40)};
  for(const ordered of [blocks,[...blocks].reverse()]) {
    assert.ok(isDeepStrictEqual(plan.rules,gh51WarmPilotPlanRules()));
    const expected=formatGh51WarmPilotSummary({summarizer,...summarizeGh51WarmPilot({plan,blocks:ordered})},{home:'',user:null})+'\n';
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-assemble'],{input:JSON.stringify({plan,blocks:ordered,summarizer}),encoding:'utf8',timeout:30000});
    assert.equal(actual.status,0,actual.stderr);
    assert.equal(actual.stdout,expected);
  }
});

test('GH-164 AC-6 warm assembly compares direction and side-cost coercions', () => {
  const rules=gh51WarmPilotPlanRules();
  const summarizer={commit:'a'.repeat(40),planCommit:'b'.repeat(40)};
  const resultFor=(baseline,candidate,field,value) => {
    const plan={groups:['off','on'],warmup:60,rules,summary:{attempts:1,comparisons:[{baseline,candidate}]}};
    const output=offset=>{
      const metric={'frame-ms':10+offset,'prepare-ms':2+offset,'first-draw-ms':3+offset,'read-ms':0.1,'parse-ms':0.2,[field]:value};
      return {warmup:60,warmupTrace:Array.from({length:60},()=>metric),metrics:metric};
    };
    const blocks=[{block:0,problems:[],outputs:{off:output(0),on:output(2)}}];
    const summary=summarizeGh51WarmPilot({plan,blocks});
    const expected=formatGh51WarmPilotSummary({summarizer,...summary},{home:'',user:null})+'\n';
    const actual=spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-assemble'],{input:JSON.stringify({plan,blocks,summarizer}),encoding:'utf8',timeout:30000});
    if(actual.status===0) assert.equal(actual.stdout,expected,`${baseline}/${candidate}/${field}/${JSON.stringify(value)}`);
    else { assert.equal(actual.status,1); assert.equal(actual.stderr.trim(),'invalid-input'); }
    return summary;
  };
  for(const field of ['read-ms','parse-ms']) for(const value of [null,true,false,'0.5',[],[0.5]]) {
    const forward=resultFor('off','on',field,value);
    const reverse=resultFor('on','off',field,value);
    assert.notDeepEqual(forward.series.cold.comparisons,reverse.series.cold.comparisons);
  }
});

test('GH-164 AC-6 warm assembly rejects altered rules and depth outside scope', () => {
  const rules=gh51WarmPilotPlanRules();
  const plan={groups:['off'],warmup:60,rules,summary:{attempts:1,comparisons:[]}};
  const blocks=[{block:0,problems:['failed'],outputs:{}}],summarizer={commit:'a'};
  const run=input=>spawnSync('dotnet',['tools/MeasurementHost/bin/Debug/net11.0/MeasurementHost.dll','warm-assemble'],{input:JSON.stringify(input),encoding:'utf8',timeout:30000});
  for(const changed of [{...rules,validTarget:'30'},{...rules,guards:[...rules.guards].reverse()},null]) {
    assert.equal(isDeepStrictEqual(changed,gh51WarmPilotPlanRules()),false);
    const result=run({plan:{...plan,rules:changed},blocks,summarizer});
    assert.equal(result.status,1); assert.equal(result.stderr.trim(),'invalid-input');
  }
  for(const [depth,accepted] of [[254,true],[255,false]]) {
    let extra=null;for(let i=0;i<depth;i++)extra=[extra];
    const data={plan,blocks,summarizer:{extra}};
    const result=run(data); assert.equal(result.status,accepted?0:1,result.stderr);
    if(accepted) assert.equal(result.stdout,formatGh51WarmPilotSummary({summarizer:data.summarizer,...summarizeGh51WarmPilot({plan,blocks})},{home:'',user:null})+'\n');
    else assert.equal(result.stderr.trim(),'depth-limit');
  }
});

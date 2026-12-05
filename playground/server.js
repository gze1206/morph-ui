import http from 'node:http';
import {readFile, writeFile, mkdtemp, cp, rm, rename, appendFile} from 'node:fs/promises';
import {spawn} from 'node:child_process';
import {tmpdir} from 'node:os';
import {dirname, join, resolve, extname} from 'node:path';
import {fileURLToPath} from 'node:url';
import {randomBytes, createHash} from 'node:crypto';
import {diagnostics} from './validate.js';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const program = join(root, 'demo/inventory/Program.fs');
const port = Number(process.env.PORT || 4173);
const key = process.env.OPENAI_API_KEY;
const model = process.env.MORPH_AI_MODEL || 'gpt-6.2-astra';
const token = randomBytes(24).toString('hex');
const hash = s => createHash('sha256').update(s).digest('hex');
let busy = false;
function run(file, args, cwd) {
  return new Promise((resolve, reject) => {
    const env = {...process.env}; delete env.OPENAI_API_KEY;
    const child = spawn(file,args,{cwd,env,detached:process.platform !== 'win32',stdio:['ignore','pipe','pipe']});
    let output = '', timedOut = false;
    const timer = setTimeout(() => { timedOut = true; try { if (process.platform === 'win32') child.kill('SIGKILL'); else process.kill(-child.pid,'SIGKILL'); } catch {} }, 30000);
    for (const stream of [child.stdout,child.stderr]) stream.on('data', chunk => { output = (output + chunk).slice(-20000); });
    child.on('error', error => { clearTimeout(timer); reject(error); });
    child.on('close', code => { clearTimeout(timer); code === 0 ? resolve(output) : reject(new Error(timedOut ? '렌더 시간이 30초를 초과했습니다.' : output || `dotnet 종료 코드 ${code}`)); });
  });
}
async function render(source) {
  const dir = await mkdtemp(join(tmpdir(),'morph-playground-'));
  try {
    await cp(join(root,'src'),join(dir,'src'),{recursive:true,filter: p => !['bin','obj'].includes(p.split('/').at(-1))});
    await cp(join(root,'demo/inventory'),join(dir,'demo/inventory'),{recursive:true,filter: p => !['bin','obj'].includes(p.split('/').at(-1))});
    await writeFile(join(dir,'demo/inventory/Program.fs'),source);
    const output = join(dir,'output.json');
    await run('dotnet',['run','--project',join(dir,'demo/inventory'),'--','100',output],dir);
    const document = JSON.parse(await readFile(output,'utf8'));
    return {document,diagnostics:diagnostics(document)};
  } finally { await rm(dir,{recursive:true,force:true}); }
}
async function body(req) {
  let data=''; for await (const chunk of req) { data += chunk; if (data.length > 500000) throw new Error('요청이 너무 큽니다.'); }
  return JSON.parse(data || '{}');
}
function json(res,status,data) { res.writeHead(status,{'Content-Type':'application/json; charset=utf-8','Cache-Control':'no-store','X-Content-Type-Options':'nosniff'}); res.end(JSON.stringify(data)); }
async function ai(instruction, source) {
  let feedback = '';
  for (let attempt=1; attempt<=3; attempt++) {
    let outcome = 'error';
    try {
      const response = await fetch('https://api.openai.com/v1/responses', {method:'POST',headers:{'Content-Type':'application/json',Authorization:`Bearer ${key}`},body:JSON.stringify({model,input:`Return only the complete updated F# file, no markdown. Preserve the entry point and output contract. Request: ${instruction}\n\nCurrent file:\n${source}\n\nPrevious diagnostics: ${feedback}`}),signal:AbortSignal.timeout(90000)});
      if (!response.ok) throw new Error(`AI 요청 실패 (HTTP ${response.status})`);
      const payload = await response.json();
      const candidate = (payload.output || []).flatMap(x => x.content || []).filter(x => x.type === 'output_text').map(x => x.text).join('\n').replace(/^```(?:fsharp|fs)?\s*\n/i,'').replace(/\n```\s*$/,'');
      if (!candidate.trim()) throw new Error('AI가 코드를 반환하지 않았습니다.');
      const rendered = await render(candidate);
      if (rendered.diagnostics.some(x => x.severity === 'error')) throw new Error(JSON.stringify(rendered.diagnostics));
      outcome = 'valid';
      return {candidate,...rendered};
    } catch (error) { feedback = error.message; if (attempt === 3) throw new Error(`AI 편집 실패: ${feedback}`); }
    finally { await appendFile(join(root,'playground','attempts.jsonl'),JSON.stringify({time:new Date().toISOString(),attempt,outcome})+'\n'); }
  }
}
const server = http.createServer(async (req,res) => {
  try {
    const url = new URL(req.url,`http://127.0.0.1:${port}`);
    if (req.method === 'GET' && url.pathname === '/api/state') { const source=await readFile(program,'utf8'); return json(res,200,{source,hash:hash(source),aiEnabled:!!key,token}); }
    if (req.method === 'POST' && url.pathname.startsWith('/api/')) {
      if (req.headers.origin !== `http://127.0.0.1:${port}` || req.headers['x-morph-token'] !== token) return json(res,403,{error:'요청 출처를 확인할 수 없습니다.'});
      if (busy) return json(res,409,{error:'다른 작업이 진행 중입니다.'});
      busy=true;
      try {
        const input=await body(req), current=await readFile(program,'utf8');
        if (input.hash !== hash(current)) return json(res,409,{error:'파일이 변경되었습니다. 새로고침 후 다시 시도하세요.'});
        if (url.pathname === '/api/ai') { if (!key) return json(res,400,{error:'OPENAI_API_KEY가 설정되지 않았습니다.'}); return json(res,200,await ai(String(input.instruction || ''),current)); }
        if (url.pathname === '/api/render' || url.pathname === '/api/save') {
          if (typeof input.source !== 'string') throw new Error('코드가 필요합니다.');
          const result=await render(input.source);
          if (url.pathname === '/api/save' && !result.diagnostics.some(x=>x.severity==='error')) {
            if (hash(await readFile(program,'utf8')) !== input.hash) throw new Error('검증 중 파일이 변경되었습니다.');
            const temp=program+'.'+randomBytes(8).toString('hex')+'.tmp';
            try { await writeFile(temp,input.source,{flag:'wx'}); await rename(temp,program); } finally { await rm(temp,{force:true}); }
            result.hash=hash(input.source);
          }
          return json(res,200,result);
        }
        return json(res,404,{error:'경로를 찾을 수 없습니다.'});
      } finally { busy=false; }
    }
    if (req.method !== 'GET') return json(res,405,{error:'지원하지 않는 요청입니다.'});
    const path = url.pathname === '/' ? '/playground/index.html' : url.pathname;
    if (!path.startsWith('/playground/') && !path.startsWith('/runtimes/threejs/')) return json(res,404,{error:'찾을 수 없습니다.'});
    const absolute=resolve(root,'.'+decodeURIComponent(path));
    if (!(absolute.startsWith(join(root,'playground')+'/') || absolute.startsWith(join(root,'runtimes/threejs')+'/')) || absolute.endsWith('attempts.jsonl') || absolute.endsWith('server.js')) return json(res,404,{error:'찾을 수 없습니다.'});
    const content=await readFile(absolute); const type={'.html':'text/html','.js':'text/javascript','.css':'text/css','.json':'application/json'}[extname(absolute)] || 'application/octet-stream';
    res.writeHead(200,{'Content-Type':type+'; charset=utf-8','X-Content-Type-Options':'nosniff'}); res.end(content);
  } catch (error) { json(res,500,{error:error.message}); }
});
server.listen(port,'127.0.0.1',()=>console.log(`Morph UI: http://127.0.0.1:${port}`));

import http from 'node:http';
import {readFile, writeFile, mkdtemp, cp, rm, rename, realpath, stat} from 'node:fs/promises';
import {spawn} from 'node:child_process';
import {tmpdir} from 'node:os';
import {basename, dirname, join, resolve, extname, relative, isAbsolute, sep} from 'node:path';
import {fileURLToPath} from 'node:url';
import {randomBytes, createHash} from 'node:crypto';
import {diagnostics} from './validate.js';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const realRoot = await realpath(root);
const program = join(root, 'demo/inventory/InventoryPanel.fs');
const theme = join(root, 'demo/inventory/Theme.fs');
const staticRoots = ['playground', 'runtimes/threejs', 'games/assets'];
const readSources = async () => ({source: await readFile(program,'utf8'), theme: await readFile(theme,'utf8')});
const sourcesHash = x => hash(JSON.stringify(x));
const port = Number(process.env.PORT || 4173);
const token = randomBytes(24).toString('hex');
const hash = s => createHash('sha256').update(s).digest('hex');
let busy = false;
function run(file, args, cwd) {
  return new Promise((resolve, reject) => {
    const env = {...process.env};
    const child = spawn(file,args,{cwd,env,detached:process.platform !== 'win32',stdio:['ignore','pipe','pipe']});
    let output = '', timedOut = false;
    const timer = setTimeout(() => { timedOut = true; try { if (process.platform === 'win32') child.kill('SIGKILL'); else process.kill(-child.pid,'SIGKILL'); } catch {} }, 120000);
    for (const stream of [child.stdout,child.stderr]) stream.on('data', chunk => { output = (output + chunk).slice(-20000); });
    child.on('error', error => { clearTimeout(timer); reject(error); });
    child.on('close', code => { clearTimeout(timer); code === 0 ? resolve(output) : reject(new Error(timedOut ? '렌더 시간이 120초를 초과했습니다.' : output || `dotnet 종료 코드 ${code}`)); });
  });
}
const cache = new Map();
async function render(source, themeSource, count = 24, columns = null) {
  const cacheKey = hash(source + themeSource) + ':' + count + ':' + columns;
  if (cache.has(cacheKey)) return cache.get(cacheKey);
  const promise = renderUncached(source, themeSource, count, columns);
  cache.set(cacheKey, promise);
  try { return await promise; } catch (error) { cache.delete(cacheKey); throw error; }
}
async function renderUncached(source, themeSource, count, columns) {
  const dir = await mkdtemp(join(tmpdir(),'morph-playground-'));
  try {
    const sourceOnly = {recursive:true,filter: p => !['bin','obj'].includes(basename(p))};
    await cp(join(root,'src'),join(dir,'src'),sourceOnly);
    await cp(join(root,'demo/inventory'),join(dir,'demo/inventory'),sourceOnly);
    await cp(join(root,'demo/GameAssets.fs'),join(dir,'demo/GameAssets.fs'));
    await cp(join(root,'global.json'),join(dir,'global.json'));
    await writeFile(join(dir,'demo/inventory/InventoryPanel.fs'),source);
    await writeFile(join(dir,'demo/inventory/Theme.fs'),themeSource);
    const output = join(dir,'output.json');
    await run('dotnet',['run','--project',join(dir,'demo/inventory'),'--',String(count),output,...(columns === null ? [] : [String(columns)])],dir);
    const document = JSON.parse(await readFile(output,'utf8'));
    return {document,diagnostics:diagnostics(document)};
  } finally { await rm(dir,{recursive:true,force:true}); }
}
async function body(req) {
  let data=''; for await (const chunk of req) { data += chunk; if (data.length > 500000) throw new Error('요청이 너무 큽니다.'); }
  return JSON.parse(data || '{}');
}
function json(res,status,data) { res.writeHead(status,{'Content-Type':'application/json; charset=utf-8','Cache-Control':'no-store','X-Content-Type-Options':'nosniff'}); res.end(JSON.stringify(data)); }

function isInside(directory, file) {
  const path = relative(directory, file);
  return path !== '' && path !== '..' && !path.startsWith('..' + sep) && !isAbsolute(path);
}

async function serveStatic(path, res) {
  const directory = staticRoots.find(dir => path.startsWith('/' + dir + '/'));
  const notFound = () => json(res,404,{error:'찾을 수 없습니다.'});
  if (!directory) return notFound();

  let decoded;
  try {
    decoded = decodeURIComponent(path);
  } catch {
    return json(res,400,{error:'잘못된 경로입니다.'});
  }
  if (decoded.includes('\0')) return json(res,400,{error:'잘못된 경로입니다.'});

  const requested = resolve(root, '.' + decoded);
  if (!isInside(join(root, directory), requested) || requested.toLowerCase().endsWith('server.js')) return notFound();

  try {
    const file = await realpath(requested);
    if (!isInside(join(realRoot, directory), file) || file.toLowerCase().endsWith('server.js')) return notFound();
    if (!(await stat(file)).isFile()) return notFound();
    const content = await readFile(file);
    const type = {'.html':'text/html','.js':'text/javascript','.css':'text/css','.json':'application/json','.png':'image/png'}[extname(requested)] || 'application/octet-stream';
    res.writeHead(200,{'Content-Type':type+'; charset=utf-8','X-Content-Type-Options':'nosniff'});
    res.end(content);
  } catch (error) {
    if (['ENOENT', 'ENOTDIR', 'EISDIR', 'ELOOP'].includes(error.code)) return notFound();
    console.error('정적 파일을 읽지 못했습니다.', error);
    return json(res,500,{error:'정적 파일을 읽지 못했습니다.'});
  }
}

const server = http.createServer(async (req,res) => {
  try {
    const url = new URL(req.url,`http://127.0.0.1:${port}`);
    if (req.method === 'GET' && url.pathname === '/api/state') { const sources=await readSources(); return json(res,200,{...sources,hash:sourcesHash(sources),token}); }
    if (req.method === 'POST' && url.pathname.startsWith('/api/')) {
      if (req.headers.origin !== `http://127.0.0.1:${server.address().port}` || req.headers['x-morph-token'] !== token) return json(res,403,{error:'요청 출처를 확인할 수 없습니다.'});
      if (busy) return json(res,409,{error:'다른 작업이 진행 중입니다.'});
      busy=true;
      try {
        const input=await body(req), current=await readSources();
        if (input.hash !== sourcesHash(current)) return json(res,409,{error:'파일이 변경되었습니다. 새로고침 후 다시 시도하세요.'});
        if (url.pathname === '/api/render' || url.pathname === '/api/save') {
          if (typeof input.source !== 'string' || typeof input.theme !== 'string') throw new Error('코드가 필요합니다.');
          const count = Number(url.searchParams.get('count') ?? 24), columns = url.searchParams.has('columns') ? Number(url.searchParams.get('columns')) : null;
          if (!Number.isSafeInteger(count) || count < 0 || count > 1000 || (columns !== null && (!Number.isSafeInteger(columns) || columns < 1 || columns > 100))) throw new Error('슬롯 수 또는 열 수가 올바르지 않습니다.');
          const result=await render(input.source,input.theme,count,columns);
          if (url.pathname === '/api/save' && !result.diagnostics.some(x=>x.severity==='error')) {
            if (sourcesHash(await readSources()) !== input.hash) throw new Error('검증 중 파일이 변경되었습니다.');
            const temp=program+'.'+randomBytes(8).toString('hex')+'.tmp';
            try { await writeFile(temp,input.source,{flag:'wx'}); await rename(temp,program); } finally { await rm(temp,{force:true}); }
            await writeFile(theme,input.theme);
            result.hash=sourcesHash({source:input.source,theme:input.theme});
          }
          return json(res,200,result);
        }
        return json(res,404,{error:'경로를 찾을 수 없습니다.'});
      } finally { busy=false; }
    }
    if (req.method !== 'GET') return json(res,405,{error:'지원하지 않는 요청입니다.'});
    await serveStatic(url.pathname === '/' ? '/playground/index.html' : url.pathname, res);
  } catch (error) { json(res,500,{error:error.message}); }
});
server.listen(port,'127.0.0.1',()=>{ console.log(`Morph UI: http://127.0.0.1:${server.address().port}`); readSources().then(({source,theme}) => render(source,theme)).catch(error => console.error('초기 렌더 실패:', error.message)); });

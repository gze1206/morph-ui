import {highlight} from "./highlight.js";
import {mountUil} from '/runtimes/threejs/renderer.js';
const $ = id => document.getElementById(id);
let token, hash, pending, mount;
function updateEditor() { const source=$("source"); $("highlight").innerHTML=highlight(source.value)+"\n"; $("gutter").textContent=Array.from({length:source.value.split("\n").length},(_,i)=>i+1).join("\n"); }
$("source").addEventListener("input",updateEditor);
$("source").addEventListener("scroll",()=>{ $("highlight").scrollTop=$("source").scrollTop; $("highlight").scrollLeft=$("source").scrollLeft; $("gutter").scrollTop=$("source").scrollTop; });
$("source").addEventListener("keydown",e=>{if(e.key==="Tab"){e.preventDefault();e.target.setRangeText("    ",e.target.selectionStart,e.target.selectionEnd,"end");updateEditor();}});
function showDiagnostics(items) { $('diagnostics').textContent = items.length ? JSON.stringify(items,null,2) : '문제가 발견되지 않았습니다.'; $('state').textContent = items.some(x=>x.severity==='error') ? '오류' : items.length ? '확인 필요' : '정상'; }
function preview(doc) { $('preview').querySelector('.loading')?.remove(); if (!mount) mount=mountUil($('preview')); mount.setDocument(doc); }
async function call(path,data) { const response=await fetch('/api/'+path,{method:'POST',headers:{'Content-Type':'application/json','X-Morph-Token':token},body:JSON.stringify({hash,...data})}); const result=await response.json(); if(!response.ok) throw new Error(result.error); return result; }
async function task(fn) { for (const id of ['save','ask','demo']) $(id).disabled=true; $('state').textContent='처리 중'; try { await fn(); } catch (e) { showDiagnostics([{severity:'error',message:e.message}]); } finally { $('save').disabled=false; $('demo').disabled=false; $('ask').disabled=!$('instruction').dataset.enabled; } }
function diff(before,after) {
  const a=before.split('\n'), b=after.split('\n'), rows=Array.from({length:a.length+1},()=>new Uint32Array(b.length+1));
  if (a.length*b.length>2_000_000) return [{kind:'remove',text:before},{kind:'add',text:after}];
  for(let i=a.length-1;i>=0;i--) for(let j=b.length-1;j>=0;j--) rows[i][j]=a[i]===b[j]?rows[i+1][j+1]+1:Math.max(rows[i+1][j],rows[i][j+1]);
  let i=0,j=0,out=[]; while(i<a.length||j<b.length) { if(i<a.length&&j<b.length&&a[i]===b[j]) {out.push({kind:'same',text:'  '+a[i++]});j++;} else if(j<b.length&&(i===a.length||rows[i][j+1]>=rows[i+1][j])) out.push({kind:'add',text:'+ '+b[j++]}); else out.push({kind:'remove',text:'- '+a[i++]}); } return out;
}
function review(source,title) { pending=source; $('review-title').textContent=title; $('diff').replaceChildren(...diff($('source').value,source).map(row=>{const div=document.createElement('div'); div.className=row.kind; div.innerHTML=highlight(row.text); return div;})); $('review').showModal(); }
$('close').onclick=$('cancel').onclick=()=> $('review').close();
$('apply').onclick=()=> { $('source').value=pending; updateEditor(); $('review').close(); showDiagnostics([{severity:'info',message:'편집기에 적용했습니다. 저장하고 반영을 눌러주세요.'}]); };
$('demo').onclick=()=> { const source=$('source').value; const patched=source.replace(/let columns = \d+/, 'let columns = 6').replace(/let sortOptions = \[([^\]]*)\]/, (all,items)=>items.includes('등급별 정리')?all:`let sortOptions = [${items}; "등급별 정리"]`); if(patched===source) return showDiagnostics([{severity:'warning',message:'고정 패치를 적용할 위치를 찾지 못했거나 이미 적용했습니다.'}]); review(patched,'시연용 고정 패치 · AI 결과가 아닙니다'); };
$('save').onclick=()=>task(async()=>{const source=$('source').value; const result=await call('save',{source}); showDiagnostics(result.diagnostics); if(result.hash){hash=result.hash;window.savedSource=source;preview(result.document);}});
$('ask').onclick=()=>task(async()=>{if($('source').value!==window.savedSource) { showDiagnostics([{severity:'warning',message:'AI 변경 전 현재 편집 내용을 먼저 저장하세요.'}]); return; } const result=await call('ai',{instruction:$('instruction').value}); showDiagnostics(result.diagnostics); review(result.candidate,'AI 변경안 · 적용 전 확인');});
try { const state=await (await fetch('/api/state')).json(); token=state.token; hash=state.hash; $('source').value=window.savedSource=state.source; updateEditor(); $('instruction').dataset.enabled=state.aiEnabled?'1':''; $('instruction').disabled=!state.aiEnabled; $('ask').disabled=!state.aiEnabled; $('ai-status').textContent=state.aiEnabled?'원하는 변경을 말로 설명해 주세요.':'AI를 사용하려면 서버에 OPENAI_API_KEY를 설정하세요.'; await task(async()=>{const result=await call('render',{source:state.source});showDiagnostics(result.diagnostics);preview(result.document);}); } catch(e) { showDiagnostics([{severity:'error',message:e.message}]); }

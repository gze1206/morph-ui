import {sampleItems, sampleState, sortItems} from "./sample-inventory.js";
import {applyExample, sortLabelForEvent} from "./inventory-example.js";
import {highlight} from "./highlight.js";
import {mountUil} from '/runtimes/threejs/renderer.js';
const $ = id => document.getElementById(id);
let currentDocument;
let items = [];
let token, hash, pending, mount, active="source", files={source:"",theme:""};
function switchTab(name) { files[active]=$("source").value; active=name; $("source").value=files[name]; updateEditor(); document.querySelectorAll(".file-tabs button").forEach(b=>b.setAttribute("aria-selected", String(b.id === (name === "source" ? "tab-panel" : "tab-theme")))); }
$("tab-panel").onclick=()=>switchTab("source"); $("tab-theme").onclick=()=>switchTab("theme");
function currentFiles() { files[active]=$("source").value; return {...files}; }
function updateEditor() { const source=$("source"); $("highlight").innerHTML=highlight(source.value)+"\n"; $("gutter").textContent=Array.from({length:source.value.split("\n").length},(_,i)=>i+1).join("\n"); }
$("source").addEventListener("input",updateEditor);
$("source").addEventListener("scroll",()=>{ $("highlight").scrollTop=$("source").scrollTop; $("highlight").scrollLeft=$("source").scrollLeft; $("gutter").scrollTop=$("source").scrollTop; });
$("source").addEventListener("keydown",e=>{if(e.key==="Tab"){e.preventDefault();e.target.setRangeText("    ",e.target.selectionStart,e.target.selectionEnd,"end");updateEditor();}});
function showDiagnostics(items) { $('diagnostics').textContent = items.length ? JSON.stringify(items,null,2) : '문제가 발견되지 않았습니다.'; $('state').textContent = items.some(x=>x.severity==='error') ? '오류' : items.length ? '확인 필요' : '정상'; }
function preview(doc) { currentDocument=doc; $('preview').querySelector('.loading')?.remove(); if (!mount) mount=mountUil($('preview')); mount.setDocument(doc); mount.setState(sampleState(items)); }
async function call(path,data) { const response=await fetch('/api/'+path+location.search,{method:'POST',headers:{'Content-Type':'application/json','X-Morph-Token':token},body:JSON.stringify({hash,...data})}); const result=await response.json(); if(!response.ok) throw new Error(result.error); return result; }
async function task(fn) { for (const id of ['save','demo']) $(id).disabled=true; $('state').textContent='처리 중'; try { await fn(); } catch (e) { showDiagnostics([{severity:'error',message:e.message}]); } finally { $('save').disabled=false; $('demo').disabled=false; } }
$('demo').onclick=()=> { switchTab('source'); const source=$('source').value; const patched=applyExample(source); if(patched===source) return showDiagnostics([{severity:'warning',message:'고정 패치를 적용할 위치를 찾지 못했거나 이미 적용했습니다.'}]); $('source').value=patched; updateEditor(); showDiagnostics([{severity:'info',message:'예시 변경을 편집기에 적용했습니다. 저장하고 반영을 눌러주세요.'}]); };
$('save').onclick=()=>task(async()=>{const data=currentFiles(); const result=await call('save',data); showDiagnostics(result.diagnostics); if(result.hash){hash=result.hash;window.savedSource=data.source;preview(result.document);}});
try { const catalog=await (await fetch('/games/assets/items/index.json')).json(); items=sampleItems(catalog); const state=await (await fetch('/api/state')).json(); token=state.token; hash=state.hash; files={source:state.source,theme:state.theme}; $('source').value=window.savedSource=state.source; switchTab('source'); await task(async()=>{const result=await call('render',files);showDiagnostics(result.diagnostics);preview(result.document);}); } catch(e) { showDiagnostics([{severity:'error',message:e.message}]); }

$('toggle-diagnostics').onclick=()=>{const pre=$('diagnostics'); pre.hidden=!pre.hidden; $('toggle-diagnostics').textContent=pre.hidden?'펼치기':'접기'; $('toggle-diagnostics').setAttribute('aria-expanded',String(!pre.hidden)); document.querySelector('.diagnostics').classList.toggle('collapsed',pre.hidden);};

let previousSort, descending = false;
window.addEventListener('uil-event', ({detail}) => {
  const label = sortLabelForEvent(currentDocument, detail);
  if (label === null || !mount) return;
  descending = previousSort === detail.event ? !descending : false;
  previousSort = detail.event;
  items = sortItems(items, detail.event.slice(5), descending);
  mount.setState({...sampleState(items), sortLabel: `${label} ${descending ? '↓' : '↑'}`});
});

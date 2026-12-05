const keywords = new Set('let module open if then else match with fun true false type member function rec in do yield for while mutable new namespace inherit interface override and or not'.split(' '));
const operations = new Set('size child background image slice tint bindText bindImage bindVisible bindWidth position text color fontSize padding spacing width height'.split(' '));
export function tokenize(source) {
  const result=[]; let i=0;
  while(i<source.length) {
    const start=i; let kind='plain', m;
    if(source.startsWith('//',i)) { i=source.indexOf('\n',i); if(i<0)i=source.length; kind='comment'; }
    else if(source.startsWith('(*',i)) { i+=2; let depth=1; while(i<source.length&&depth) { if(source.startsWith('(*',i)){depth++;i+=2;} else if(source.startsWith('*)',i)){depth--;i+=2;} else i++; } kind='comment'; }
    else if(source[i]==='"') { i++; while(i<source.length){if(source[i]==='\\'){i+=2;continue;} if(source[i++]==='"')break;} i=Math.min(i,source.length); kind='string'; }
    else if((m=source.slice(i).match(/^\d+(?:\.\d+)?/))) {i+=m[0].length;kind='number';}
    else if((m=source.slice(i).match(/^[A-Za-z_][\w\x27]*/))) {i+=m[0].length;kind=keywords.has(m[0])?'keyword':operations.has(m[0])?'operation':/^[A-Z]/.test(m[0])?'type':'plain';}
    else if((m=source.slice(i).match(/^(?:\|>|->|[=+*<>|]+)/))) {i+=m[0].length;kind='operator';}
    else i++;
    result.push({kind,text:source.slice(start,i)});
  }
  return result;
}
export function highlight(source) { const escape=s=>s.replace(/[&<>]/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;'}[c])); return tokenize(source).map(t=>t.kind==='plain'?escape(t.text):`<span class="tok-${t.kind}">${escape(t.text)}</span>`).join(''); }

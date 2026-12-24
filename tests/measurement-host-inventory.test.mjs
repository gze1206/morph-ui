import test from 'node:test';
import assert from 'node:assert/strict';
import {execFileSync} from 'node:child_process';
import {existsSync, readFileSync} from 'node:fs';

// GH-164 AC-9: the platform proposal distinguishes the implemented Job boundary from formal activation.
test('GH-164 AC-9 platform proposal reflects the Windows Job boundary', () => {
  const text = readFileSync('docs/gh-164-formal-platform-proposal.md', 'utf8');
  assert.match(text, /실제 Windows Job 경계는 별도로 구현했다/);
  assert.match(text, /정식 실행기에는 연결하지 않았다/);
  assert.doesNotMatch(text, /기본 경계는 모든 시작을 거부하며 실제 Job 보조기, 프로세스 그룹, 환경 전달과 입력 교체 실험은 수행하지 않았다/);
  assert.doesNotMatch(text, /운영자 조사까지 들고 있는 안과의 선택은 운영자 확인이 필요하다/);
});

// GH-164 AC-1: the partial inventory covers tracked candidates and labels page code correctly.
test('GH-164 AC-1 lists tracked candidates and identifies page artifacts', () => {
  const paths = execFileSync('git', ['ls-files', 'tools', 'tests', 'runtimes/threejs'], {encoding: 'utf8'}).trim().split(/\r?\n/)
    .filter(p => /\.(?:js|mjs|cjs)$/.test(p) && /benchmark|gh51|gh-51|gh-28|gh-29|gh30|binding-index/.test(p));
  const text = readFileSync('docs/gh-164-measurement-inventory.md', 'utf8');
  for (const path of paths) assert.ok(text.includes('`' + path + '` |'), path);
  assert.match(text, /`runtimes\/threejs\/benchmark-manual-hud\.js` \| 페이지 코드\(테스트에서도 호출\), artifact 유지/);
});

// GH-164 AC-1: each inventory row has all five columns, including imports and consumers.
test('GH-164 AC-1 inventory rows retain all five columns', () => {
  const text = readFileSync('docs/gh-164-measurement-inventory.md', 'utf8');
  const rows = text.split(/\r?\n/).filter(line => line.startsWith('| `'));
  assert.ok(rows.length >= 80);
  for (const row of rows) assert.equal(row.split('|').length, 7, row.slice(0, 120));
});

// GH-164 AC-1: a file-by-file flow ledger identifies execution, outputs, consumers and retention reasons.
test('GH-164 AC-1 flow ledger covers dynamic dispatch and every candidate', () => {
  const paths = execFileSync('git', ['ls-files', 'tools', 'tests', 'runtimes/threejs'], {encoding:'utf8'}).trim().split(/\r?\n/)
    .filter(p => /\.(?:js|mjs|cjs)$/.test(p) && /benchmark|gh51|gh-51|gh-28|gh-29|gh30|binding-index/.test(p));
  assert.equal(existsSync('docs/gh-164-measurement-flow.md'),true,'flow ledger exists');
  const text = readFileSync('docs/gh-164-measurement-flow.md','utf8');
  const rows = text.split(/\r?\n/).filter(line => line.startsWith('| `'));
  for (const path of paths) assert.ok(rows.some(row => row.startsWith('| `'+path+'` |')),path);
  for (const row of rows) { const columns = row.split('|'); assert.equal(columns.length,7,row.slice(0,100)); for (const value of columns.slice(1,-1)) assert.ok(value.trim()); }
  for (const marker of ['gh51-browser-runner.mjs','gh51-pilot-process.mjs','gh51-job-process.mjs','playwrightPath','commands[group]','GODOT_BIN']) assert.ok(text.includes(marker),marker);
});

// GH-164 AC-1: the flow ledger must include every tracked static import consumer.
test('GH-164 AC-1 flow ledger includes tracked static import consumers', async () => {
  const {posix} = await import('node:path');
  const files=execFileSync('git',['ls-files','tools','tests','runtimes'],{encoding:'utf8'}).trim().split(/\r?\n/).filter(p=>/\.(?:js|mjs|cjs)$/.test(p));
  const text=readFileSync('docs/gh-164-measurement-flow.md','utf8');
  const rows=new Map(text.split(/\r?\n/).filter(line=>line.startsWith('| `')).map(line=>{const c=line.split('|');return [c[1].trim().slice(1,-1),c[4]];}));
  for (const importer of files) {
    const source=readFileSync(importer,'utf8');
    for (const match of source.matchAll(/\b(?:import|export)\s+(?:[^;'"`]*?\s+from\s*)?['"]([^'"]+)['"]/g)) {
      if (!match[1].startsWith('.')) continue;
      const target=posix.normalize(posix.join(posix.dirname(importer),match[1]));
      if (rows.has(target)) assert.ok(rows.get(target).includes(importer),`${target} missing consumer ${importer}`);
    }
  }
  assert.ok(rows.get('tools/gh51-summary.mjs').includes('tools/gh51-warm-pilot.mjs'),'warm pilot raw consumer');
});

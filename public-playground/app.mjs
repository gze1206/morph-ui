import { createPreview } from './preview.mjs';

const examples = new Map([
  ['hud', new URL('../public-dsl/examples/hud.morph', import.meta.url)],
  ['inventory', new URL('../public-dsl/examples/inventory.morph', import.meta.url)],
]);
const source = document.querySelector('#source');
const example = document.querySelector('#example');
const compileButton = document.querySelector('#compile');
const cancelButton = document.querySelector('#cancel');
const downloadButton = document.querySelector('#download');
const status = document.querySelector('#result');
let generation = 0;
let worker;
let timeout;
let latest;
let preview;

function invalidate(message) {
  generation++;
  worker?.terminate();
  worker = undefined;
  clearTimeout(timeout);
  latest = undefined;
  cancelButton.disabled = true;
  downloadButton.disabled = true;
  status.textContent = message;
}

function compile() {
  invalidate('컴파일 중');
  const active = generation;
  try {
    worker = new Worker(new URL('./compile-worker.mjs', import.meta.url), { type: 'module' });
  } catch {
    invalidate('컴파일 Worker를 시작할 수 없습니다.');
    return;
  }
  cancelButton.disabled = false;
  timeout = setTimeout(() => invalidate('컴파일 제한 시간(2초)을 넘었습니다.'), 2000);
  worker.addEventListener('error', () => {
    if (generation === active) invalidate('컴파일 Worker에서 오류가 발생했습니다.');
  });
  worker.addEventListener('message', ({ data }) => {
    if (generation !== active) return;
    invalidate('');
    if (!data.ok) {
      const { code, message, position } = data.diagnostics[0];
      status.textContent = position.line + ':' + position.column + ' · ' + code + ' · ' + message;
      return;
    }
    try {
      preview ??= createPreview(document.querySelector('#preview'));
      preview.show(data.document);
      latest = JSON.stringify(data.document);
      downloadButton.disabled = false;
      status.textContent = '컴파일 완료 · ' + data.document.name;
    } catch (error) {
      status.textContent = '미리 보기 오류 · ' + error.message;
    }
  });
  worker.postMessage(source.value);
}

async function loadExample() {
  invalidate('예제 불러오는 중');
  const active = generation;
  compileButton.disabled = true;
  try {
    const response = await fetch(examples.get(example.value), { redirect: 'error' });
    if (!response.ok) throw new Error('Example unavailable');
    const text = await response.text();
    if (generation !== active) return;
    source.value = text;
    compileButton.disabled = false;
    compile();
  } catch {
    if (generation !== active) return;
    compileButton.disabled = false;
    status.textContent = '예제를 불러올 수 없습니다.';
  }
}

source.addEventListener('input', () => {
  compileButton.disabled = false;
  invalidate('입력이 바뀌었습니다. 컴파일을 실행하세요.');
});
example.addEventListener('change', loadExample);
compileButton.addEventListener('click', compile);
cancelButton.addEventListener('click', () => invalidate('컴파일을 취소했습니다.'));
downloadButton.addEventListener('click', () => {
  if (!latest) return;
  const url = URL.createObjectURL(new Blob([latest], { type: 'application/json' }));
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = 'morph-ui.uil.json';
  anchor.click();
  setTimeout(() => URL.revokeObjectURL(url), 0);
});

loadExample();

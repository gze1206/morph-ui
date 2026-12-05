import { createPreview } from './preview.mjs';
import examples from './examples.mjs';
import { fitsUtf8, readWorkerReply, sourceBytes, workerDeadlineMs } from './limits.mjs';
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
  if (document.activeElement === cancelButton) compileButton.focus();
  cancelButton.disabled = true;
  downloadButton.disabled = true;
  status.textContent = message;
}

function compile() {
  invalidate('컴파일 중');
  const input = source.value;
  if (!fitsUtf8(input, sourceBytes)) {
    status.textContent = '1:1 · source-limit · 소스의 UTF-8 크기는 최대 65,536바이트입니다.';
    return;
  }
  const active = generation;
  try {
    worker = new Worker(new URL('./compile-worker.mjs', import.meta.url), { type: 'module' });
  } catch {
    invalidate('컴파일 Worker를 시작할 수 없습니다.');
    return;
  }
  cancelButton.disabled = false;
  timeout = setTimeout(() => invalidate('컴파일 제한 시간(2초)을 넘었습니다.'), workerDeadlineMs);
  worker.addEventListener('error', event => {
    event.preventDefault();
    if (generation === active) invalidate('컴파일 Worker에서 오류가 발생했습니다.');
  });
  worker.addEventListener('messageerror', () => {
    if (generation === active) invalidate('컴파일 Worker 응답을 읽을 수 없습니다.');
  });
  worker.addEventListener('message', ({ data }) => {
    if (generation !== active) return;
    invalidate('');
    let reply;
    try {
      reply = readWorkerReply(data);
    } catch (error) {
      status.textContent = '컴파일 응답 오류 · ' + error.message;
      return;
    }
    if (reply.diagnostic) {
      const { code, message, position } = reply.diagnostic;
      status.textContent = position.line + ':' + position.column + ' · ' + code + ' · ' + message;
      return;
    }
    try {
      preview ??= createPreview(document.querySelector('#preview'));
      preview.show(reply.document);
      latest = reply.json;
      downloadButton.disabled = false;
      status.textContent = '컴파일 완료 · ' + reply.document.name;
    } catch (error) {
      status.textContent = '미리 보기 오류 · ' + error.message;
    }
  });
  worker.postMessage(input);
}

function loadExample() {
  source.value = examples.get(example.value);
  compileButton.disabled = false;
  compile();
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

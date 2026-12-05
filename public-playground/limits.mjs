import { resolveBinding } from '../runtimes/threejs/bindings.js';
import { validateUil } from '../runtimes/threejs/uil-loader.js';
import { resolvePublicAsset } from './asset-policy.mjs';

const utf8 = new TextEncoder();
export const sourceBytes = 65536;
export const outputBytes = 131072;
export const canvasSize = 1280;
export const workerDeadlineMs = 2000;
const viewportSize = 2048;
const layoutSize = 8192;
const textLength = 1024;
const textPixels = 2097152;
const imageCount = 64;
const nodes = 512;
const depth = 24;

export function fitsUtf8(text, limit) {
  return typeof text === 'string' && text.length <= limit && utf8.encode(text).byteLength <= limit;
}

export function readWorkerReply(reply) {
  if (reply?.ok === true && fitsUtf8(reply.json, outputBytes)) {
    return { json: reply.json, document: JSON.parse(reply.json) };
  }
  const diagnostic = reply?.diagnostics?.[0];
  if (reply?.ok === false && typeof diagnostic?.code === 'string' && diagnostic.code.length <= 32
      && typeof diagnostic.message === 'string' && diagnostic.message.length <= 4096
      && [diagnostic.position?.line, diagnostic.position?.column]
        .every(value => Number.isSafeInteger(value) && value >= 1 && value <= sourceBytes + 1)) {
    return { diagnostic };
  }
  throw new Error('worker-response · 컴파일 응답을 읽을 수 없습니다.');
}

export function validatePreview(doc, state) {
  let nodeCount = 0;
  function checkTree(node, level) {
    if (!node || typeof node !== 'object') throw new Error('uil-shape · UIL 노드가 필요합니다.');
    if (level > depth || ++nodeCount > nodes) {
      throw new Error('tree-limit · 미리 보기 트리 한도를 넘었습니다.');
    }
    if (Array.isArray(node.children)) {
      for (const child of node.children) checkTree(child, level + 1);
    }
  }
  checkTree(doc?.root, 1);
  validateUil(doc);

  const { width, height } = doc.viewport;
  if ([width, height].some(value => value < 1 || value > viewportSize)) {
    throw new Error('viewport-limit · 뷰포트의 각 변은 1~2,048이어야 합니다.');
  }

  let pixels = 0;
  let images = 0;
  function checkResources(node) {
    const { x, y, width, height } = node.layout;
    if ([x, y, width, height, ...(node.style?.imageSlice ?? [])].some(value => Math.abs(value) > layoutSize)
        || (node.style?.fontSize ?? 0) > viewportSize) {
      throw new Error('layout-limit · 노드의 좌표, 크기 또는 글자 크기 한도를 넘었습니다.');
    }
    const { image, text } = resolveBinding(node, state);
    if ([node.style?.image, image].some(value => value != null && !resolvePublicAsset(value))) {
      throw new Error('asset-limit · 등록된 미리 보기 에셋만 사용할 수 있습니다.');
    }
    if ((node.style?.image != null || node.bind?.image != null) && ++images > imageCount) {
      throw new Error('image-count-limit · 이미지 노드는 최대 64개까지 사용할 수 있습니다.');
    }
    if ([node.text, node.icon, node.bind?.text, text].some(value => value != null && value.length > textLength)) {
      throw new Error('text-limit · 미리 보기 문자열의 길이 한도를 넘었습니다.');
    }
    if (text != null) {
      pixels += Math.min(viewportSize, Math.ceil(width)) * Math.min(viewportSize, Math.ceil(height));
      if (pixels > textPixels) throw new Error('text-pixels-limit · 텍스트 캔버스 예산을 넘었습니다.');
    }
    for (const child of node.children ?? []) checkResources(child);
  }
  checkResources(doc.root);
}

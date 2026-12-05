import {validateUil} from '../runtimes/threejs/uil-loader.js';

export function diagnostics(doc) {
  try { validateUil(doc); } catch (error) { return [{severity:'error', message:error.message}]; }
  const result = [];
  function visit(node, px, py) {
    const {x, y, width, height} = node.layout;
    const left = px + x, top = py + y;
    if (left < 0 || left + width > doc.viewport.width) result.push({severity:'error', id:node.id, message:'가로 영역이 뷰포트를 벗어났습니다.'});
    if (top < 0 || top + height > doc.viewport.height) result.push({severity:'warning', id:node.id, message:'세로 영역이 뷰포트를 벗어났습니다.'});
    for (const child of node.children || []) visit(child, left, top);
  }
  visit(doc.root, 0, 0);
  return result;
}

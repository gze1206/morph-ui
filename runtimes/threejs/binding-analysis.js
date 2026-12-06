// Experimental data is accepted only when it exactly describes this document.
export function validatedBindingAnalysis(document, analysis) {
  if (!Array.isArray(analysis)) return null;
  const expected = new Set();
  let supported = true;
  function visit(node) {
    const bind = node.bind ?? {};
    if (Object.keys(bind).some(key => !["text", "width", "visible", "image"].includes(key))) supported = false;
    for (const match of (bind.text ?? '').matchAll(/\{([^{}]+)\}/g)) expected.add(JSON.stringify([match[1], node.id, 'text']));
    for (const field of ['width', 'visible', 'image']) {
      if (bind[field] != null) expected.add(JSON.stringify([bind[field], node.id, field]));
    }
    for (const child of node.children ?? []) visit(child);
  }
  visit(document.root);
  if (!supported) return null;
  const observed = new Set();
  const byNode = new Map();
  for (const entry of analysis) {
    if (!Array.isArray(entry) || entry.length !== 3 || entry.some(value => typeof value !== 'string')) return null;
    const encoded = JSON.stringify(entry);
    if (!expected.has(encoded) || observed.has(encoded)) return null;
    observed.add(encoded);
    const [key, id] = entry;
    if (!byNode.has(id)) byNode.set(id, new Set());
    byNode.get(id).add(key);
  }
  return observed.size === expected.size ? byNode : null;
}


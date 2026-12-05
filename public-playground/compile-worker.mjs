import { compileDsl } from '../public-dsl/compiler.mjs';

self.addEventListener('message', event => {
  const result = compileDsl(event.data);
  self.postMessage(result.ok ? { ok: true, json: JSON.stringify(result.document) } : result);
});

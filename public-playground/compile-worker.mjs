import { compileDsl } from '../public-dsl/compiler.mjs';

self.addEventListener('message', event => {
  self.postMessage(compileDsl(event.data));
});

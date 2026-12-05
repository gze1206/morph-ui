import { readFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { extname, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

import { servedFiles } from './build.mjs';
import { responseHeaders } from './response-headers.mjs';

const mimeTypes = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.mjs': 'text/javascript; charset=utf-8',
  '.png': 'image/png',
};

export async function servePublicPlayground(directory, port = 0) {
  const server = createServer(async (request, response) => {
    const path = request.url === '/' ? 'index.html' : request.url.slice(1);
    if (!['GET', 'HEAD'].includes(request.method) || !servedFiles.has(path)) {
      response.writeHead(404, responseHeaders).end();
      return;
    }
    try {
      const content = await readFile(join(directory, path));
      response.writeHead(200, {
        ...responseHeaders,
        'Content-Type': mimeTypes[extname(path)] || 'text/plain; charset=utf-8',
        'Content-Length': content.length,
      }).end(request.method === 'HEAD' ? undefined : content);
    } catch {
      response.writeHead(404, responseHeaders).end();
    }
  });
  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(port, '127.0.0.1', resolve);
  });
  return {
    url: 'http://127.0.0.1:' + server.address().port + '/',
    close: () => new Promise((resolve, reject) => {
      server.close(error => error ? reject(error) : resolve());
    }),
  };
}

if (process.argv[1] && pathToFileURL(process.argv[1]).href === import.meta.url) {
  const { url } = await servePublicPlayground(fileURLToPath(
    new URL('../out/public-playground/', import.meta.url),
  ), 4173);
  console.log(url);
}

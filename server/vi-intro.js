'use strict';

const fs = require('node:fs/promises');
const path = require('node:path');

const PUBLIC_DIR = path.join(__dirname, 'public');
const ROUTES = new Map([
  ['/vi/', ['vi-intro.html', 'text/html; charset=utf-8']],
  ['/vi', ['vi-intro.html', 'text/html; charset=utf-8']],
  ['/vi/vi-intro.css', ['vi-intro.css', 'text/css; charset=utf-8']],
  ['/vi/vi-intro.js', ['vi-intro.js', 'text/javascript; charset=utf-8']],
]);

async function handleViIntro(request, response, pathname) {
  const route = ROUTES.get(pathname);
  if (!route) return false;
  if (request.method !== 'GET' && request.method !== 'HEAD') {
    response.writeHead(405, { Allow: 'GET, HEAD', 'Cache-Control': 'no-store' });
    response.end();
    return true;
  }

  const [file, contentType] = route;
  let body;
  try {
    body = await fs.readFile(path.join(PUBLIC_DIR, file));
  } catch (error) {
    if (error.code === 'ENOENT') {
      response.writeHead(503, { 'Cache-Control': 'no-store', 'Retry-After': '30' });
      response.end();
      return true;
    }
    throw error;
  }

  response.writeHead(200, {
    'Content-Type': contentType,
    'Content-Length': body.length,
    'Cache-Control': 'no-cache',
  });
  response.end(request.method === 'HEAD' ? undefined : body);
  return true;
}

module.exports = { handleViIntro };

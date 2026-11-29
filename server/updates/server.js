'use strict';

const crypto = require('node:crypto');
const { constants } = require('node:fs');
const fs = require('node:fs/promises');
const http = require('node:http');
const path = require('node:path');
const { pipeline } = require('node:stream/promises');
const { PACKAGE, loadManifest, hashPackage } = require('./metadata');

function createUpdateHandler({ dataDirectory, publicKey }) {
  const root = path.resolve(dataDirectory);
  let activePackages = 0;
  const validatedPackages = new Map();
  return async (request, response) => {
    const route = /^\/api\/launcher\/updates\/([a-z0-9-]{1,24})\/(latest|packages\/([A-Za-z0-9.-]{1,80}))$/.exec(request.url);
    if (!route) return send(request, response, 404, 'not_found');
    if (!['GET', 'HEAD'].includes(request.method)) return send(request, response, 405, 'method_not_allowed', { Allow: 'GET, HEAD' });
    const [, channel, endpoint, file] = route;
    if (file && !PACKAGE.test(file)) return send(request, response, 404, 'not_found');
    if (file && activePackages >= 16) return send(request, response, 503, 'too_busy');
    if (file) activePackages++;
    let handle;
    try {
      // Resolve the active release once so a concurrent symlink switch cannot mix releases.
      const active = await fs.realpath(root);
      const channelDir = path.join(active, channel);
      if (!(await fs.lstat(channelDir)).isDirectory()) throw new Error('Expected a regular channel directory.');
      const { data, bytes } = await loadManifest(path.join(channelDir, 'latest.json'), publicKey);
      if (data.channel !== channel) throw new Error('Channel mismatch.');
      if (endpoint === 'latest') return send(request, response, 200, bytes, {
        'Content-Type': 'application/json; charset=utf-8',
        ETag: '"' + crypto.createHash('sha256').update(bytes).digest('hex') + '"',
      });
      if (file !== data.packageFile) return send(request, response, 404, 'not_found');
      const packageDir = path.join(channelDir, 'packages');
      if (!(await fs.lstat(packageDir)).isDirectory()) throw new Error('Expected a regular package directory.');
      const filePath = path.join(packageDir, file);
      if (!(await fs.lstat(filePath)).isFile()) throw new Error('Expected a regular package file.');
      handle = await fs.open(filePath, constants.O_RDONLY | (constants.O_NOFOLLOW ?? 0));
      const stat = await handle.stat({ bigint: true });
      const id = [stat.dev, stat.ino, stat.size, stat.mtimeNs, stat.ctimeNs, data.sha256].join(':');
      if (!validatedPackages.has(id)) {
        if (validatedPackages.size >= 64) validatedPackages.delete(validatedPackages.keys().next().value);
        const check = hashPackage(handle, data);
        validatedPackages.set(id, check);
        try { await check; } catch (error) { validatedPackages.delete(id); throw error; }
      } else await validatedPackages.get(id);
      response.writeHead(200, {
        'Content-Type': 'application/zip', 'Content-Length': data.sizeBytes,
        'Cache-Control': 'no-store', 'X-Content-Type-Options': 'nosniff',
        'Content-Disposition': 'attachment; filename="' + file + '"',
      });
      if (request.method === 'HEAD') response.end();
      else await pipeline(handle.createReadStream({ autoClose: false, start: 0, end: data.sizeBytes - 1 }), response);
    } catch {
      if (!response.headersSent && !response.destroyed) send(request, response, 503, 'update_unavailable');
      else response.destroy();
    } finally {
      if (handle) await handle.close().catch(() => {});
      if (file) activePackages--;
    }
  };
}

function send(request, response, status, body, headers = {}) {
  const bytes = Buffer.isBuffer(body) ? body : Buffer.from(body);
  response.writeHead(status, { 'X-Content-Type-Options': 'nosniff', 'Cache-Control': 'no-store', 'Content-Length': bytes.length, ...headers });
  response.end(request.method === 'HEAD' ? undefined : bytes);
}

async function loadPublicKey(file) {
  if (!file) throw new Error('UPDATE_MANIFEST_PUBLIC_KEY_FILE must point to the pinned public key.');
  const pem = await fs.readFile(file, 'utf8');
  if (!pem.startsWith('-----BEGIN PUBLIC KEY-----')) throw new Error('Expected a public SPKI PEM.');
  const key = crypto.createPublicKey(pem);
  if (key.asymmetricKeyType !== 'rsa' || key.asymmetricKeyDetails.modulusLength < 2048) throw new Error('Expected RSA-2048 or larger.');
  return key;
}

if (require.main === module) {
  (async () => {
    const host = process.env.UPDATE_HOST || '127.0.0.1';
    const port = Number(process.env.UPDATE_PORT || 8790);
    const dataDirectory = process.env.UPDATE_DATA_DIR;
    if (!dataDirectory || !['127.0.0.1', '::1'].includes(host) || !Number.isInteger(port) || port < 1 || port > 65535)
      throw new Error('Configure UPDATE_DATA_DIR, a loopback UPDATE_HOST, and a valid UPDATE_PORT.');
    const publicKey = await loadPublicKey(process.env.UPDATE_MANIFEST_PUBLIC_KEY_FILE);
    http.createServer(createUpdateHandler({ dataDirectory, publicKey })).listen(port, host);
  })().catch(error => { console.error(error.message); process.exitCode = 1; });
}

module.exports = { createUpdateHandler, loadPublicKey };

'use strict';

const crypto = require('node:crypto');
const fs = require('node:fs/promises');
const path = require('node:path');
const { loadPublicKey } = require('./server');
const { CHANNEL, loadManifest, hashPackage } = require('./metadata');

async function verifyRelease(root, channel, publicKey) {
  if (typeof channel !== 'string' || /\s/.test(channel) || !CHANNEL.test(channel)) throw new Error('Invalid channel.');
  const directory = path.join(root, channel);
  const manifest = path.join(directory, 'latest.json');
  const packages = path.join(directory, 'packages');
  for (const entry of [root, directory, packages]) if (!(await fs.lstat(entry)).isDirectory()) throw new Error('Expected a real release directory.');
  if (!(await fs.lstat(manifest)).isFile()) throw new Error('Expected a regular manifest file.');
  const { bytes, data } = await loadManifest(manifest, publicKey);
  if (data.channel !== channel) throw new Error('Channel mismatch.');
  const file = path.join(packages, data.packageFile);
  if (!(await fs.lstat(file)).isFile()) throw new Error('Expected a regular package file.');
  const handle = await fs.open(file, 'r');
  try { await hashPackage(handle, data); } finally { await handle.close(); }
  return { ...data, manifestSha256: crypto.createHash('sha256').update(bytes).digest('hex') };
}

if (require.main === module) {
  (async () => {
    const [, , root, channel, keyFile] = process.argv;
    console.log(JSON.stringify(await verifyRelease(root, channel, await loadPublicKey(keyFile))));
  })().catch(() => { console.error('Candidate release verification failed.'); process.exitCode = 1; });
}

module.exports = { verifyRelease };

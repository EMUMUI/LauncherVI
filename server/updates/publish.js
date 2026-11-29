'use strict';

const crypto = require('node:crypto');
const fs = require('node:fs/promises');
const path = require('node:path');
const { CHANNEL, MAX_PACKAGE_BYTES, validVersion, releaseVersion, hashPackage, verifyEnvelope } = require('./metadata');

async function publish({ packagePath, outputDirectory, version, channel, signingKey }) {
  version = releaseVersion(version);
  if (!validVersion(version) || typeof channel !== 'string' || /\s/.test(channel) || !CHANNEL.test(channel)) throw new Error('Invalid version or channel.');
  if (signingKey.type !== 'private' || signingKey.asymmetricKeyType !== 'rsa' || signingKey.asymmetricKeyDetails.modulusLength < 2048)
    throw new Error('Expected RSA-2048 or larger signing key.');
  const root = path.resolve(outputDirectory);
  const name = 'LauncherVI-' + version + '.zip';
  // Exclusive creation: this tool never changes an existing release or a live feed.
  await fs.mkdir(root);
  const channelDir = path.join(root, channel);
  try {
    await fs.mkdir(path.join(channelDir, 'packages'), { recursive: true });
    const target = path.join(channelDir, 'packages', name);
    const source = await fs.stat(packagePath);
    if (!source.isFile() || source.size < 1 || source.size > MAX_PACKAGE_BYTES) throw new Error('Unsupported package size.');
    await fs.copyFile(packagePath, target);
    const handle = await fs.open(target, 'r');
    let data;
    try {
      const stat = await handle.stat();
      if (stat.size < 1 || stat.size > MAX_PACKAGE_BYTES) throw new Error('Unsupported package size.');
      const hash = crypto.createHash('sha256');
      for await (const chunk of handle.createReadStream({ autoClose: false })) hash.update(chunk);
      data = { schema: 1, channel, version, packageFile: name, sizeBytes: stat.size, sha256: hash.digest('hex'), publishedAt: new Date().toISOString() };
      await hashPackage(handle, data);
    } finally { await handle.close(); }
    const payload = Buffer.from(JSON.stringify(data));
    const signature = crypto.sign('sha256', payload, { key: signingKey, padding: crypto.constants.RSA_PKCS1_PSS_PADDING, saltLength: 32 });
    const envelope = Buffer.from(JSON.stringify({ payload: payload.toString('base64'), signature: signature.toString('base64') }) + '\n');
    verifyEnvelope(envelope, crypto.createPublicKey(signingKey));
    await fs.writeFile(path.join(channelDir, 'latest.json'), envelope, { flag: 'wx' });
    return { outputDirectory: root, packageName: name };
  } catch (error) {
    // Keep the incomplete bundle for operator inspection. There is no live feed to roll back.
    throw new Error('Release bundle preparation failed; do not deploy the incomplete output.', { cause: error });
  }
}

if (require.main === module) {
  (async () => {
    const [, , packagePath, outputDirectory, version, channel = 'stable'] = process.argv;
    if (!packagePath || !outputDirectory || !version || !process.env.UPDATE_SIGNING_KEY_FILE)
      throw new Error('Usage: node publish.js <package.zip> <new-output-dir> <version> [channel]; set UPDATE_SIGNING_KEY_FILE in the offline signing environment.');
    const signingKey = crypto.createPrivateKey(await fs.readFile(process.env.UPDATE_SIGNING_KEY_FILE));
    console.log(JSON.stringify(await publish({ packagePath, outputDirectory, version, channel, signingKey })));
  })().catch(error => { console.error(error.message); process.exitCode = 1; });
}

module.exports = { publish };

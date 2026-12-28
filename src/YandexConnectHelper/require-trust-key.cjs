const { readFile } = require('node:fs/promises');
const { createPublicKey } = require('node:crypto');
const path = require('node:path');

module.exports = async function requireTrustKey() {
  const pem = await readFile(path.join(__dirname, 'trust-key.pem'), 'utf8');
  if (!/^-----BEGIN PUBLIC KEY-----\r?\n[A-Za-z0-9+/=\r\n]+-----END PUBLIC KEY-----\s*$/.test(pem) ||
      createPublicKey(pem).asymmetricKeyType !== 'ed25519') {
    throw new Error('trust-key.pem must contain exactly one Ed25519 public key.');
  }
};

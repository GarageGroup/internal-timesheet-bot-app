const { execFileSync } = require('node:child_process');
const { createPrivateKey, createPublicKey, sign } = require('node:crypto');
const { readFile, writeFile } = require('node:fs/promises');
const path = require('node:path');
const { createInterface } = require('node:readline/promises');
const { TunnelManagementHttpClient, ManagementApiVersions } = require('@microsoft/dev-tunnels-management');
const { parseAuthorizationUrl, parseTicket, ticketLifetimeMs } = require('./enrollment.cjs');

function cliJson(executable, args) {
  try {
    return JSON.parse(execFileSync(executable, [...args, '--json'], {
      encoding: 'utf8',
      stdio: ['ignore', 'pipe', 'pipe'],
      timeout: 30_000,
      windowsHide: true,
    }));
  } catch {
    throw new Error('The Dev Tunnels command failed. Confirm the operator is signed in and the tunnel is running.');
  }
}

async function main() {
  const [devtunnel, tunnelName, signingKeyFile, output] = process.argv.slice(2);
  if (!devtunnel || !tunnelName || !signingKeyFile ||
      !output || path.extname(output).toLowerCase() !== '.wikiconnect') {
    throw new Error('Usage: npm run ticket -- <devtunnel executable> <tunnel ID> <private key file> <output.wikiconnect>');
  }

  const privateKey = createPrivateKey(await readFile(signingKeyFile));
  if (privateKey.asymmetricKeyType !== 'ed25519') {
    throw new Error('The enrollment signing key must be Ed25519.');
  }

  const input = createInterface({ input: process.stdin, output: process.stdout });
  let authorizationUrl;
  try {
    authorizationUrl = (await input.question('Paste the Yandex CLI sign-in URL: ')).trim();
  } finally {
    input.close();
  }
  let callbackPort;
  try {
    callbackPort = parseAuthorizationUrl(authorizationUrl);
  } catch {
    throw new Error('The URL must be a Yandex CLI federated sign-in URL.');
  }

  const grant = cliJson(devtunnel, ['token', tunnelName, '--scopes', 'connect']);
  const qualifiedId = grant.tunnelId ?? grant.tunneldId;
  const { token, scope } = grant;
  if (typeof qualifiedId !== 'string' || typeof token !== 'string' || scope !== 'connect') {
    throw new Error('The Dev Tunnels CLI did not return a connect-only grant.');
  }
  const [tunnelId, clusterId] = qualifiedId.split('.');
  const api = new TunnelManagementHttpClient({ name: 'timesheet-connect-yandex' }, ManagementApiVersions.Version20230927preview);
  let tunnel;
  try {
    tunnel = await api.getTunnel({ tunnelId, clusterId }, { accessToken: token, includePorts: true });
  } catch {
    throw new Error('Could not read the active private tunnel from Microsoft.');
  }
  if (tunnel?.ports?.length !== 1 || tunnel.ports[0].portNumber !== callbackPort || tunnel.endpoints?.length !== 1) {
    throw new Error('The tunnel must have one active host and expose exactly the Yandex callback port.');
  }
  const { tunnel: details } = cliJson(devtunnel, ['show', tunnelName]);
  const access = details?.accessControl;
  const entries = Array.isArray(access) ? access : access?.entries;
  if (!details || (access && !Array.isArray(entries)) ||
      entries?.some(entry => String(entry.type).toLowerCase() === 'anonymous')) {
    throw new Error('Use a private tunnel without anonymous access.');
  }

  const { connectionMode, hostId, hostPublicKeys, clientRelayUri } = tunnel.endpoints[0];
  const ticket = Buffer.from(JSON.stringify({
    version: 1,
    expiresAt: Date.now() + ticketLifetimeMs,
    authorizationUrl,
    endpoint: { connectionMode, hostId, hostPublicKeys, clientRelayUri },
    tunnelId,
    clusterId,
    connectToken: token,
  }));
  const envelope = JSON.stringify({
    payload: ticket.toString('base64url'),
    signature: sign(null, ticket, privateKey).toString('base64url'),
  });
  parseTicket(envelope, createPublicKey(privateKey));
  await writeFile(output, envelope, { flag: 'wx', mode: 0o600 });
  console.log('Created a signed enrollment file. Share it through your approved private channel.');
}

main().catch(error => {
  if (error.code === 'EEXIST') {
    console.error('Choose an output path that does not already exist.');
  } else {
    console.error(error.message);
  }
  process.exitCode = 1;
});

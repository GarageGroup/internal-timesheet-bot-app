const assert = require('node:assert/strict');
const { generateKeyPairSync, sign } = require('node:crypto');
const { once } = require('node:events');
const { createServer, connect } = require('node:net');
const { test } = require('node:test');
const { forwardEnrollment, parseTicket } = require('./enrollment.cjs');

const signer = generateKeyPairSync('ed25519');

function authorizationUrl(port) {
  const url = new URL('https://auth.yandex.cloud/oauth/authorize');
  url.search = new URLSearchParams({
    client_id: 'yc.oauth.public-sdk',
    response_type: 'code',
    redirect_uri: `http://127.0.0.1:${port}/auth/callback`,
    state: 'synthetic-state',
    code_challenge_method: 'S256',
    code_challenge: 'synthetic-challenge',
  });
  return url.href;
}

function signedTicket(overrides = {}, key = signer.privateKey) {
  const payload = Buffer.from(JSON.stringify({
    version: 1,
    expiresAt: Date.now() + 60_000,
    authorizationUrl: authorizationUrl(42121),
    tunnelId: 'test-tunnel',
    clusterId: 'test-cluster',
    connectToken: 'synthetic-connect-token',
    endpoint: {
      connectionMode: 'TunnelRelay',
      hostId: 'test-host',
      hostPublicKeys: ['synthetic-host-key'],
      clientRelayUri: 'wss://example.rel.tunnels.api.visualstudio.com/api/v1/Client/Connect/test-tunnel',
    },
    ...overrides,
  }));
  return JSON.stringify({
    payload: payload.toString('base64url'),
    signature: sign(null, payload, key).toString('base64url'),
  });
}

test('a signed invitation preserves the original Yandex URL and loopback port', () => {
  const ticket = parseTicket(signedTicket(), signer.publicKey);
  assert.equal(ticket.callbackPort, 42121);
  assert.equal(ticket.authorizationUrl, authorizationUrl(42121));
  assert.deepEqual(ticket.tunnel.accessTokens, { connect: 'synthetic-connect-token' });
});

test('rejects expired, untrusted and non-loopback invitations', () => {
  assert.throws(() => parseTicket(signedTicket({ expiresAt: 0 }), signer.publicKey), /expired/);
  const otherKey = generateKeyPairSync('ed25519').privateKey;
  assert.throws(() => parseTicket(signedTicket({}, otherKey), signer.publicKey), /Untrusted/);
  const externalRedirect = authorizationUrl(42121).replace('127.0.0.1', 'example.test');
  assert.throws(() => parseTicket(signedTicket({ authorizationUrl: externalRedirect }), signer.publicKey), /Unexpected/);
});

async function listen(server) {
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  return server.address().port;
}

function fakeTunnel(remotePort, callbackPort) {
  let filter;
  return {
    portForwarding(callback) {
      filter = callback;
      return { dispose() {} };
    },
    connectionStatusChanged() {
      return { dispose() {} };
    },
    async connect() {
      const callback = { portNumber: callbackPort, cancel: false };
      const extra = { portNumber: callbackPort + 1, cancel: false };
      filter(callback);
      filter(extra);
      assert.equal(callback.cancel, false);
      assert.equal(extra.cancel, true);
      assert.equal(this.acceptLocalConnectionsForForwardedPorts, false);
    },
    async waitForForwardedPort(port) {
      assert.equal(port, callbackPort);
    },
    async connectToForwardedPort(port) {
      assert.equal(port, callbackPort);
      const socket = connect(remotePort, '127.0.0.1');
      await once(socket, 'connect');
      return socket;
    },
    async dispose() {},
  };
}

test('the callback listener is ready before the browser opens', { timeout: 5000 }, async () => {
  const echo = createServer(socket => socket.pipe(socket));
  const remotePort = await listen(echo);
  const reserved = createServer();
  const callbackPort = await listen(reserved);
  await new Promise(resolve => reserved.close(resolve));
  const cancel = new AbortController();
  const ticket = parseTicket(signedTicket({ authorizationUrl: authorizationUrl(callbackPort) }), signer.publicKey);
  try {
    const outcome = await forwardEnrollment(ticket, async url => {
      assert.equal(url, authorizationUrl(callbackPort));
      const browser = connect(callbackPort, '127.0.0.1');
      try {
        await once(browser, 'connect');
        browser.write('synthetic callback');
        const [response] = await once(browser, 'data');
        assert.equal(response.toString(), 'synthetic callback');
      } finally {
        browser.destroy();
        cancel.abort();
      }
    }, cancel.signal, fakeTunnel(remotePort, callbackPort));
    assert.equal(outcome, 'cancelled');
  } finally {
    echo.close();
  }
});

test('an occupied callback port prevents the browser from opening', { timeout: 5000 }, async () => {
  const occupied = createServer();
  const callbackPort = await listen(occupied);
  const ticket = parseTicket(signedTicket({ authorizationUrl: authorizationUrl(callbackPort) }), signer.publicKey);
  try {
    await assert.rejects(forwardEnrollment(ticket, () => assert.fail('browser opened'),
      new AbortController().signal, fakeTunnel(0, callbackPort)), { code: 'EADDRINUSE' });
  } finally {
    occupied.close();
  }
});

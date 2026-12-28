const assert = require('node:assert/strict');
const { once } = require('node:events');
const { createServer } = require('node:net');
const { test } = require('node:test');
const { authorizeFromTelegram, parseActivation } = require('./automatic.cjs');

const invite = '1'.repeat(64);
const id = '2'.repeat(64);
const secret = '3'.repeat(64);
const messages = { callbackAccepted: 'Return to Telegram', callbackFailed: 'Sign-in failed' };

function authorization(port) {
  const url = new URL('https://auth.yandex.cloud/oauth/authorize');
  url.search = new URLSearchParams({
    client_id: 'yc.oauth.public-sdk',
    response_type: 'code',
    state: 'test-state',
    code_challenge_method: 'S256',
    code_challenge: 'test-challenge',
    redirect_uri: `http://127.0.0.1:${port}/auth/callback`,
  });
  return url.href;
}

async function listen(server) {
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  return server.address().port;
}

function fakeAzure(port) {
  let callback;
  return async (url, options) => {
    const path = new URL(url).pathname;
    assert.equal(options.redirect, 'error');
    if (path === '/wiki-connect/session') {
      assert.equal(options.method, 'POST');
      assert.equal(options.headers.Authorization, `Bearer ${invite}`);
      return Response.json({ id, secret, expires: new Date(Date.now() + 10_000) });
    }
    assert.equal(path, `/wiki-connect/session/${id}`);
    assert.equal(options.headers.Authorization, `Bearer ${secret}`);
    if (options.method === 'POST') {
      assert.equal(options.body, '?state=test-state&code=test-code');
      callback = options.body;
      return new Response(null, { status: 202 });
    }
    return Response.json(callback ? { status: 'connected' } : { status: 'ready', authorizationUrl: authorization(port) });
  };
}

test('only the exact Telegram activation scheme and code are accepted', () => {
  assert.equal(parseActivation(`timesheet-wiki-connect://open/${invite}`), invite);
  assert.equal(parseActivation(`timesheet-wiki-connect://example.test/${invite}`), undefined);
  assert.equal(parseActivation(`timesheet-wiki-connect://open/${invite}?server=example.test`), undefined);
});

test('the browser callback is forwarded to Azure and the helper waits for confirmation', { timeout: 5000 }, async () => {
  const reserved = createServer();
  const port = await listen(reserved);
  await new Promise(resolve => reserved.close(resolve));
  const result = await authorizeFromTelegram(invite, async url => {
    assert.equal(url, authorization(port));
    const rejected = await fetch(`http://127.0.0.1:${port}/auth/callback?state=wrong&code=test-code`);
    assert.equal(rejected.status, 400);
    const callback = await fetch(`http://127.0.0.1:${port}/auth/callback?state=test-state&code=test-code`);
    assert.equal(callback.status, 200);
    assert.equal(await callback.text(), messages.callbackAccepted);
  }, new AbortController().signal, messages, fakeAzure(port));
  assert.equal(result, 'connected');
});

test('the Telegram flow does not open sign-in on an occupied local port', { timeout: 5000 }, async () => {
  const occupied = createServer();
  const port = await listen(occupied);
  try {
    await assert.rejects(authorizeFromTelegram(invite, () => assert.fail('browser opened'),
      new AbortController().signal, messages, fakeAzure(port)), { code: 'EADDRINUSE' });
  } finally {
    occupied.close();
  }
});

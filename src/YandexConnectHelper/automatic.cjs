const { createServer } = require('node:http');
const { setTimeout: delay } = require('node:timers/promises');
const { parseAuthorizationUrl } = require('./enrollment.cjs');

const origin = 'https://func-internal-gtimesheet-test.azurewebsites.net';
const idPattern = /^[a-f0-9]{64}$/;
const loopback = '127.0.0.1';

function parseActivation(value) {
  if (typeof value !== 'string') {
    return undefined;
  }
  return /^timesheet-wiki-connect:\/\/open\/([a-f0-9]{64})\/?$/.exec(value)?.[1];
}

async function authorizeFromTelegram(code, openBrowser, signal, messages, request = fetch) {
  if (!idPattern.test(code)) {
    throw new Error('Invalid enrollment activation');
  }

  let server;
  let responseInProgress = false;
  let callbackDelivered = false;
  let callbackFailed = false;
  const cancelled = new AbortController();
  const hardDeadline = AbortSignal.timeout(250_000);
  const stop = AbortSignal.any([signal, hardDeadline, cancelled.signal]);

  async function send(path, key, method, body) {
    const response = await request(origin + path, {
      method,
      body,
      headers: { Authorization: `Bearer ${key}` },
      redirect: 'error',
      cache: 'no-store',
      signal: AbortSignal.any([stop, AbortSignal.timeout(15_000)]),
    });
    if (!response.ok) {
      throw new Error('The enrollment request was refused');
    }
    return response;
  }

  try {
    const session = await (await send('/wiki-connect/session', code, 'POST')).json();
    if (!idPattern.test(session.id) || !idPattern.test(session.secret) || !Number.isFinite(Date.parse(session.expires))) {
      throw new Error('Invalid enrollment session');
    }
    const sessionPath = `/wiki-connect/session/${session.id}`;

    while (Date.now() < Date.parse(session.expires)) {
      const state = await (await send(sessionPath, session.secret, 'GET')).json();
      if (state.status === 'connected') {
        return 'connected';
      }
      if (state.status === 'failed' || callbackFailed) {
        return 'failed';
      }
      if (state.status === 'ready' && !server) {
        const port = parseAuthorizationUrl(state.authorizationUrl);
        const expectedState = new URL(state.authorizationUrl).searchParams.get('state');
        server = createServer({ maxHeaderSize: 16_384, requestTimeout: 15_000 }, async (incoming, outgoing) => {
          const target = /^\/auth\/callback(\?[!-~]{1,8191})$/.exec(incoming.url ?? '');
          const parameters = new URLSearchParams(target?.[1]);
          const [returnedState, extraState] = parameters.getAll('state');
          const [authorizationCode, extraCode] = parameters.getAll('code');
          outgoing.setHeader('Cache-Control', 'no-store');
          outgoing.setHeader('Content-Type', 'text/plain; charset=utf-8');
          outgoing.setHeader('Referrer-Policy', 'no-referrer');
          if (incoming.method !== 'GET' || !target || returnedState !== expectedState || extraState !== undefined) {
            outgoing.writeHead(400).end();
            return;
          }
          if (callbackDelivered || responseInProgress) {
            outgoing.writeHead(409).end();
            return;
          }
          if (!authorizationCode || extraCode !== undefined || parameters.has('error')) {
            callbackFailed = true;
            outgoing.writeHead(400).end(messages.callbackFailed);
            return;
          }

          responseInProgress = true;
          try {
            await send(sessionPath, session.secret, 'POST', target[1]);
            callbackDelivered = true;
            outgoing.writeHead(200).end(messages.callbackAccepted);
          } catch {
            callbackFailed = true;
            outgoing.writeHead(502).end(messages.callbackFailed);
          } finally {
            responseInProgress = false;
          }
        });

        await new Promise((resolve, reject) => {
          server.once('error', reject);
          server.listen({ host: loopback, port, exclusive: true }, resolve);
        });
        stop.throwIfAborted();
        await openBrowser(state.authorizationUrl);
      }
      await delay(800, undefined, { signal: stop });
    }
    return 'expired';
  } catch (error) {
    if (signal.aborted) {
      return 'cancelled';
    }
    if (hardDeadline.aborted) {
      return 'expired';
    }
    throw error;
  } finally {
    cancelled.abort();
    if (server?.listening) {
      server.close();
      server.closeAllConnections();
    }
  }
}

module.exports = { authorizeFromTelegram, parseActivation };

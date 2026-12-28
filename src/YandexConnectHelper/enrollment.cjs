const { createServer } = require('node:net');
const { verify } = require('node:crypto');
const { CancellationTokenSource } = require('vscode-jsonrpc');
const { ConnectionStatus, TunnelRelayTunnelClient } = require('@microsoft/dev-tunnels-connections');

const ticketLifetimeMs = 10 * 60 * 1000;
const maxTicketBytes = 32 * 1024;
const loopback = '127.0.0.1';

function parseAuthorizationUrl(value) {
  if (typeof value !== 'string' || value.length > 4096) {
    throw new Error('Invalid sign-in URL');
  }

  const url = new URL(value);
  const redirect = new URL(url.searchParams.get('redirect_uri'));
  const port = Number(redirect.port);
  if (url.origin !== 'https://auth.yandex.cloud' || url.pathname !== '/oauth/authorize' ||
      url.username || url.password || url.hash ||
      url.searchParams.get('client_id') !== 'yc.oauth.public-sdk' ||
      url.searchParams.get('response_type') !== 'code' ||
      url.searchParams.get('code_challenge_method') !== 'S256' ||
      !url.searchParams.get('code_challenge') || !url.searchParams.get('state') ||
      url.searchParams.getAll('redirect_uri').length !== 1 ||
      redirect.protocol !== 'http:' || redirect.hostname !== loopback ||
      redirect.pathname !== '/auth/callback' || redirect.username || redirect.password ||
      redirect.search || redirect.hash || port < 1024 || port > 65535) {
    throw new Error('Unexpected Yandex CLI sign-in URL');
  }

  return port;
}

function parseTicket(text, trustKey, now = Date.now()) {
  if (Buffer.byteLength(text) > maxTicketBytes) {
    throw new Error('Enrollment file is too large');
  }

  const envelope = JSON.parse(text);
  if (!/^[\w-]+$/.test(envelope?.payload ?? '') ||
      !/^[\w-]+$/.test(envelope?.signature ?? '')) {
    throw new Error('Invalid enrollment signature');
  }
  const payload = Buffer.from(envelope.payload, 'base64url');
  const signature = Buffer.from(envelope.signature, 'base64url');
  if (!verify(null, payload, trustKey, signature)) {
    throw new Error('Untrusted enrollment file');
  }
  const ticket = JSON.parse(payload.toString('utf8'));
  if (ticket?.version !== 1 || !Number.isSafeInteger(ticket.expiresAt) ||
      ticket.expiresAt <= now || ticket.expiresAt - now > ticketLifetimeMs) {
    throw new Error('Enrollment file is invalid or expired');
  }

  const callbackPort = parseAuthorizationUrl(ticket.authorizationUrl);
  const { endpoint, tunnelId, clusterId, connectToken } = ticket;
  const relay = new URL(endpoint?.clientRelayUri);
  if (endpoint?.connectionMode !== 'TunnelRelay' ||
      !relay.hostname.endsWith('.rel.tunnels.api.visualstudio.com') ||
      relay.protocol !== 'wss:' || relay.username || relay.password || relay.port || relay.hash ||
      !relay.pathname.startsWith('/api/v1/Client/Connect/') ||
      typeof endpoint.hostId !== 'string' || !endpoint.hostId ||
      !Array.isArray(endpoint.hostPublicKeys) || !endpoint.hostPublicKeys.length ||
      !endpoint.hostPublicKeys.every(key => typeof key === 'string' && key.length > 0) ||
      typeof tunnelId !== 'string' || !/^[a-z0-9-]{1,63}$/i.test(tunnelId) ||
      typeof clusterId !== 'string' || !/^[a-z0-9-]{1,32}$/i.test(clusterId) ||
      typeof connectToken !== 'string' || !/^[A-Za-z0-9._~+/-]+=*$/.test(connectToken) ||
      connectToken.length > 8192) {
    throw new Error('Invalid private tunnel details');
  }

  return {
    authorizationUrl: ticket.authorizationUrl,
    callbackPort,
    expiresAt: ticket.expiresAt,
    tunnel: {
      tunnelId,
      clusterId,
      endpoints: [{
        connectionMode: endpoint.connectionMode,
        hostId: endpoint.hostId,
        hostPublicKeys: endpoint.hostPublicKeys,
        clientRelayUri: endpoint.clientRelayUri,
      }],
      accessTokens: { connect: connectToken },
    },
  };
}

async function forwardEnrollment(ticket, openBrowser, signal, client = new TunnelRelayTunnelClient()) {
  const cancellation = new CancellationTokenSource();
  const sockets = new Set();
  let stopReason;
  let complete;
  const stopped = new Promise(resolve => { complete = resolve; });
  function stop(reason) {
    if (stopReason === undefined) {
      stopReason = reason;
      cancellation.cancel();
      complete(reason);
    }
  }

  const abort = () => stop('cancelled');
  const deadline = setTimeout(() => stop('expired'), Math.max(0, ticket.expiresAt - Date.now()));
  signal.addEventListener('abort', abort, { once: true });
  client.acceptLocalConnectionsForForwardedPorts = false;
  const ports = client.portForwarding(event => {
    event.cancel = event.portNumber !== ticket.callbackPort;
  });
  const connection = client.connectionStatusChanged(event => {
    if (event.status === ConnectionStatus.Disconnected) {
      stop('disconnected');
    }
  });

  const server = createServer({ pauseOnConnect: true }, socket => {
    if (sockets.size >= 8) {
      socket.destroy();
      return;
    }

    sockets.add(socket);
    let remote;
    socket.on('error', () => remote?.destroy());
    socket.once('close', () => {
      sockets.delete(socket);
      remote?.destroy();
    });

    client.connectToForwardedPort(ticket.callbackPort, cancellation.token).then(stream => {
      remote = stream;
      if (socket.destroyed) {
        stream.destroy();
        return;
      }

      stream.on('error', () => socket.destroy());
      stream.once('close', () => socket.destroy());
      socket.pipe(stream).pipe(socket);
    }, () => socket.destroy());
  });

  try {
    if (signal.aborted) {
      return 'cancelled';
    }
    if (ticket.expiresAt <= Date.now()) {
      return 'expired';
    }
    await client.connect(ticket.tunnel, { enableReconnect: false, enableRetry: false }, cancellation.token);
    await client.waitForForwardedPort(ticket.callbackPort, cancellation.token);
    await new Promise((resolve, reject) => {
      server.once('error', reject);
      server.listen({ host: loopback, port: ticket.callbackPort, exclusive: true }, resolve);
    });
    if (stopReason === undefined) {
      await openBrowser(ticket.authorizationUrl);
    }
    return await stopped;
  } catch (error) {
    if (stopReason === 'cancelled' || stopReason === 'expired') {
      return stopReason;
    }
    throw error;
  } finally {
    clearTimeout(deadline);
    signal.removeEventListener('abort', abort);
    ports.dispose();
    connection.dispose();
    cancellation.dispose();
    for (const socket of sockets) {
      socket.destroy();
    }
    if (server.listening) {
      server.close();
    }
    await client.dispose();
  }
}

module.exports = { forwardEnrollment, maxTicketBytes, parseAuthorizationUrl, parseTicket, ticketLifetimeMs };

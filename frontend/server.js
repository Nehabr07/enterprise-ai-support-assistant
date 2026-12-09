'use strict';

/**
 * Node.js gateway: serves the chat UI and reverse-proxies /api and /health to the
 * ASP.NET Core backend. Streams responses through unbuffered so Server-Sent Events
 * reach the browser token by token. No dependencies — Node's standard library only.
 */

const http = require('node:http');
const https = require('node:https');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');

const MIME_TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.ico': 'image/x-icon',
};

const SECURITY_HEADERS = {
  'X-Content-Type-Options': 'nosniff',
  'X-Frame-Options': 'DENY',
  'Referrer-Policy': 'no-referrer',
  'Content-Security-Policy':
    "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'",
};

// Hop-by-hop headers must not be forwarded by a proxy (RFC 9110 §7.6.1).
const HOP_BY_HOP = new Set([
  'connection', 'keep-alive', 'proxy-authenticate', 'proxy-authorization',
  'te', 'trailer', 'transfer-encoding', 'upgrade',
]);

function stripHopByHop(headers) {
  const result = {};
  for (const [name, value] of Object.entries(headers)) {
    if (!HOP_BY_HOP.has(name.toLowerCase())) result[name] = value;
  }
  return result;
}

function isProxied(pathname) {
  return pathname === '/health' || pathname.startsWith('/api/');
}

function sendJson(res, status, body) {
  if (res.headersSent) {
    res.destroy();
    return;
  }
  res.writeHead(status, { 'Content-Type': 'application/problem+json' });
  res.end(JSON.stringify(body));
}

function createGateway({ backendUrl, publicDir, logger = console }) {
  const backend = new URL(backendUrl);
  const transport = backend.protocol === 'https:' ? https : http;
  const root = path.resolve(publicDir);

  function proxy(req, res, url, requestId) {
    const forwardedFor = [req.headers['x-forwarded-for'], req.socket.remoteAddress]
      .filter(Boolean)
      .join(', ');

    const upstream = transport.request(
      {
        protocol: backend.protocol,
        hostname: backend.hostname,
        port: backend.port,
        method: req.method,
        path: url.pathname + url.search,
        headers: {
          ...stripHopByHop(req.headers),
          host: backend.host,
          'x-request-id': requestId,
          'x-forwarded-for': forwardedFor,
          'x-forwarded-proto': 'http',
        },
      },
      (upstreamRes) => {
        res.writeHead(upstreamRes.statusCode || 502, {
          ...stripHopByHop(upstreamRes.headers),
          'x-request-id': requestId,
        });
        if (typeof res.flushHeaders === 'function') res.flushHeaders();
        upstreamRes.pipe(res);
      },
    );

    upstream.on('error', (err) => {
      logger.error(`[gateway] ${requestId} backend error: ${err.message}`);
      sendJson(res, 502, {
        status: 502,
        title: 'Backend unavailable',
        detail: 'The support API is not reachable. Is the ASP.NET Core backend running?',
      });
    });

    // If the browser goes away (e.g. user closes the tab mid-stream), cancel the
    // backend request too, so the AI call is cancelled and stops costing tokens.
    res.on('close', () => {
      if (!res.writableFinished) upstream.destroy();
    });

    req.pipe(upstream);
  }

  function serveStatic(req, res, pathname) {
    if (req.method !== 'GET' && req.method !== 'HEAD') {
      res.writeHead(405, { Allow: 'GET, HEAD' });
      res.end();
      return;
    }

    let relative;
    try {
      relative = decodeURIComponent(pathname);
    } catch {
      res.writeHead(400);
      res.end('Bad request');
      return;
    }
    if (relative.endsWith('/')) relative += 'index.html';

    const filePath = path.resolve(root, '.' + path.posix.normalize('/' + relative));
    if (filePath !== root && !filePath.startsWith(root + path.sep)) {
      res.writeHead(403);
      res.end('Forbidden');
      return;
    }

    fs.stat(filePath, (err, stats) => {
      if (err || !stats.isFile()) {
        res.writeHead(404, { 'Content-Type': 'text/plain; charset=utf-8', ...SECURITY_HEADERS });
        res.end('Not found');
        return;
      }

      res.writeHead(200, {
        'Content-Type': MIME_TYPES[path.extname(filePath).toLowerCase()] || 'application/octet-stream',
        'Content-Length': stats.size,
        'Cache-Control': 'no-cache',
        ...SECURITY_HEADERS,
      });

      if (req.method === 'HEAD') {
        res.end();
        return;
      }
      fs.createReadStream(filePath).pipe(res);
    });
  }

  return http.createServer((req, res) => {
    const started = process.hrtime.bigint();
    const incomingId = req.headers['x-request-id'];
    const requestId =
      typeof incomingId === 'string' && /^[\w-]{1,64}$/.test(incomingId) ? incomingId : crypto.randomUUID();

    res.on('finish', () => {
      const ms = Number(process.hrtime.bigint() - started) / 1e6;
      logger.log(`[gateway] ${req.method} ${req.url} -> ${res.statusCode} (${ms.toFixed(1)} ms) id=${requestId}`);
    });

    let url;
    try {
      url = new URL(req.url, 'http://localhost');
    } catch {
      res.writeHead(400);
      res.end('Bad request');
      return;
    }

    if (isProxied(url.pathname)) {
      proxy(req, res, url, requestId);
    } else {
      serveStatic(req, res, url.pathname);
    }
  });
}

module.exports = { createGateway };

if (require.main === module) {
  const port = Number(process.env.PORT || 3000);
  const backendUrl = process.env.BACKEND_URL || 'http://localhost:5080';
  const server = createGateway({ backendUrl, publicDir: path.join(__dirname, 'public') });

  server.listen(port, () => {
    console.log(`Support Assistant UI: http://localhost:${port}`);
    console.log(`Proxying /api and /health to ${backendUrl}`);
  });

  const shutdown = () => server.close(() => process.exit(0));
  process.on('SIGINT', shutdown);
  process.on('SIGTERM', shutdown);
}

'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const http = require('node:http');
const path = require('node:path');
const { createGateway } = require('../server.js');

const silent = { log() {}, error() {} };

function listen(server) {
  return new Promise((resolve) => server.listen(0, '127.0.0.1', () => resolve(server.address().port)));
}

function close(server) {
  return new Promise((resolve) => server.close(resolve));
}

/** A stand-in for the ASP.NET Core backend. */
function createFakeBackend() {
  return http.createServer((req, res) => {
    if (req.url === '/health') {
      res.writeHead(200, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ status: 'ok', aiProvider: 'mock' }));
      return;
    }

    if (req.url === '/api/echo') {
      let body = '';
      req.on('data', (c) => { body += c; });
      req.on('end', () => {
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({
          method: req.method,
          body,
          requestId: req.headers['x-request-id'],
          forwardedFor: req.headers['x-forwarded-for'],
          host: req.headers.host,
        }));
      });
      return;
    }

    if (req.url.endsWith('/stream')) {
      res.writeHead(200, { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-cache' });
      res.write('event: token\ndata: {"text":"Hello "}\n\n');
      setTimeout(() => {
        res.write('event: token\ndata: {"text":"world"}\n\n');
        res.end('event: done\ndata: {"route":"IT Support"}\n\n');
      }, 150);
      return;
    }

    res.writeHead(404, { 'Content-Type': 'application/problem+json' });
    res.end(JSON.stringify({ status: 404, title: 'Not found' }));
  });
}

async function setup(t) {
  const backend = createFakeBackend();
  const backendPort = await listen(backend);
  const gateway = createGateway({
    backendUrl: `http://127.0.0.1:${backendPort}`,
    publicDir: path.join(__dirname, '..', 'public'),
    logger: silent,
  });
  const port = await listen(gateway);
  t.after(async () => {
    await close(gateway);
    await close(backend);
  });
  return `http://127.0.0.1:${port}`;
}

test('serves the chat UI with security headers', async (t) => {
  const base = await setup(t);
  const res = await fetch(`${base}/`);
  assert.equal(res.status, 200);
  assert.match(res.headers.get('content-type'), /text\/html/);
  assert.match(res.headers.get('content-security-policy'), /default-src 'self'/);
  assert.equal(res.headers.get('x-content-type-options'), 'nosniff');
  assert.match(await res.text(), /Support Assistant/);

  const js = await fetch(`${base}/app.js`);
  assert.match(js.headers.get('content-type'), /javascript/);
});

test('blocks path traversal outside the public folder', async (t) => {
  const base = await setup(t);
  for (const p of ['/..%2fserver.js', '/%2e%2e/%2e%2e/package.json', '/../package.json']) {
    const res = await fetch(`${base}${p}`);
    assert.ok([403, 404].includes(res.status), `${p} returned ${res.status}`);
    assert.doesNotMatch(await res.text(), /createGateway|"name"/);
  }
});

test('returns 404 for unknown static files', async (t) => {
  const base = await setup(t);
  const res = await fetch(`${base}/nope.html`);
  assert.equal(res.status, 404);
});

test('proxies API calls with body, request id and forwarded-for', async (t) => {
  const base = await setup(t);
  const res = await fetch(`${base}/api/echo`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Request-Id': 'abc-123' },
    body: JSON.stringify({ message: 'hi' }),
  });
  assert.equal(res.status, 200);
  assert.equal(res.headers.get('x-request-id'), 'abc-123');
  const echoed = await res.json();
  assert.equal(echoed.method, 'POST');
  assert.equal(echoed.body, '{"message":"hi"}');
  assert.equal(echoed.requestId, 'abc-123');
  assert.match(echoed.forwardedFor, /127\.0\.0\.1/);
  assert.match(echoed.host, /^127\.0\.0\.1:\d+$/);
});

test('generates a request id when none or an unsafe one is sent', async (t) => {
  const base = await setup(t);
  const res = await fetch(`${base}/api/echo`, { headers: { 'X-Request-Id': 'bad id with spaces' } });
  const { requestId } = await res.json();
  assert.match(requestId, /^[0-9a-f-]{36}$/);
});

test('passes backend error statuses through', async (t) => {
  const base = await setup(t);
  const res = await fetch(`${base}/api/missing`);
  assert.equal(res.status, 404);
  assert.equal((await res.json()).title, 'Not found');
});

test('streams Server-Sent Events without buffering', async (t) => {
  const base = await setup(t);
  const started = Date.now();
  const res = await fetch(`${base}/api/chat/sessions/x/stream`, { method: 'POST' });
  assert.equal(res.headers.get('content-type'), 'text/event-stream');

  const reader = res.body.pipeThrough(new TextDecoderStream()).getReader();
  const first = await reader.read();
  const firstChunkMs = Date.now() - started;
  assert.match(first.value, /Hello/);
  assert.ok(firstChunkMs < 140, `first chunk should arrive before the backend finishes (took ${firstChunkMs} ms)`);

  let rest = '';
  for (;;) {
    const { value, done } = await reader.read();
    if (done) break;
    rest += value;
  }
  assert.match(rest, /world/);
  assert.match(rest, /event: done/);
});

test('returns 502 problem details when the backend is down', async (t) => {
  const gateway = createGateway({
    backendUrl: 'http://127.0.0.1:1',
    publicDir: path.join(__dirname, '..', 'public'),
    logger: silent,
  });
  const port = await listen(gateway);
  t.after(() => close(gateway));

  const res = await fetch(`http://127.0.0.1:${port}/health`);
  assert.equal(res.status, 502);
  assert.equal((await res.json()).title, 'Backend unavailable');
});

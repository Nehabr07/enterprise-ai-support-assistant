'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const { createSseParser } = require('../public/sse.js');

function collect(chunks) {
  const events = [];
  const parser = createSseParser((e) => events.push(e));
  for (const chunk of chunks) parser.push(chunk);
  parser.flush();
  return events;
}

test('parses named events', () => {
  const events = collect(['event: token\ndata: {"text":"Hi"}\n\nevent: done\ndata: {}\n\n']);
  assert.deepEqual(events, [
    { event: 'token', data: '{"text":"Hi"}' },
    { event: 'done', data: '{}' },
  ]);
});

test('handles events split across chunks', () => {
  const events = collect(['event: tok', 'en\ndata: {"te', 'xt":"a"}\n', '\n']);
  assert.deepEqual(events, [{ event: 'token', data: '{"text":"a"}' }]);
});

test('handles CRLF line endings, including a CR/LF split across chunks', () => {
  const events = collect(['data: one\r', '\n\r\ndata: two\r\n\r\n']);
  assert.deepEqual(events.map((e) => e.data), ['one', 'two']);
});

test('joins multi-line data and ignores comments', () => {
  const events = collect([': keep-alive\n\ndata: line1\ndata: line2\n\n']);
  assert.deepEqual(events, [{ event: 'message', data: 'line1\nline2' }]);
});

test('flush emits a final event without trailing blank line', () => {
  const events = collect(['event: done\ndata: {"ok":true}']);
  assert.deepEqual(events, [{ event: 'done', data: '{"ok":true}' }]);
});

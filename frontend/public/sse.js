/**
 * Minimal Server-Sent Events parser for fetch() streams (EventSource only supports GET,
 * but sending a message needs POST). Works in the browser and in Node for tests.
 */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) {
    module.exports = factory();
  } else {
    root.SseParser = factory();
  }
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  function parseBlock(raw) {
    let event = 'message';
    const data = [];

    for (const line of raw.split('\n')) {
      if (line === '' || line.startsWith(':')) continue; // blank or comment
      const colon = line.indexOf(':');
      const field = colon === -1 ? line : line.slice(0, colon);
      let value = colon === -1 ? '' : line.slice(colon + 1);
      if (value.startsWith(' ')) value = value.slice(1);

      if (field === 'event') event = value;
      else if (field === 'data') data.push(value);
    }

    return data.length ? { event, data: data.join('\n') } : null;
  }

  function createSseParser(onEvent) {
    let buffer = '';

    function drain() {
      let boundary;
      while ((boundary = buffer.indexOf('\n\n')) !== -1) {
        const block = buffer.slice(0, boundary);
        buffer = buffer.slice(boundary + 2);
        const evt = parseBlock(block);
        if (evt) onEvent(evt);
      }
    }

    return {
      push(text) {
        buffer += text;
        // Normalise line endings, keeping a trailing \r in case its \n arrives in the next chunk.
        const keepCr = buffer.endsWith('\r');
        buffer = buffer.replace(/\r\n?/g, '\n');
        if (keepCr) buffer = buffer.slice(0, -1) + '\r';
        drain();
      },
      flush() {
        buffer = buffer.replace(/\r/g, '\n');
        drain();
        if (buffer.trim()) {
          const evt = parseBlock(buffer);
          if (evt) onEvent(evt);
        }
        buffer = '';
      },
    };
  }

  return { createSseParser, parseBlock };
});

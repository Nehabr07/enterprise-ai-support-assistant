/* Enterprise AI Support Assistant — chat client (vanilla JavaScript, no build step). */
(() => {
  'use strict';

  const MAX_LENGTH = 4000;
  const STORAGE_KEY = 'support-assistant.sessionId';

  const els = {
    messages: document.getElementById('messages'),
    emptyState: document.getElementById('empty-state'),
    form: document.getElementById('composer'),
    input: document.getElementById('input'),
    send: document.getElementById('send'),
    counter: document.getElementById('counter'),
    error: document.getElementById('error'),
    newChat: document.getElementById('new-chat'),
    routeBadge: document.getElementById('route-badge'),
    providerBadge: document.getElementById('provider-badge'),
  };

  const state = { sessionId: null, busy: false };

  // ---------- Storage (may be unavailable, e.g. in private mode) ----------
  const storage = {
    get() {
      try { return sessionStorage.getItem(STORAGE_KEY); } catch { return null; }
    },
    set(value) {
      try { sessionStorage.setItem(STORAGE_KEY, value); } catch { /* ignore */ }
    },
    clear() {
      try { sessionStorage.removeItem(STORAGE_KEY); } catch { /* ignore */ }
    },
  };

  // ---------- API ----------
  class ApiError extends Error {
    constructor(status, message) {
      super(message);
      this.status = status;
    }
  }

  async function toApiError(response) {
    let detail = `Request failed (${response.status}).`;
    try {
      const problem = await response.json();
      detail = problem.detail || problem.title || detail;
    } catch { /* body was not JSON */ }
    if (response.status === 429) detail = 'You are sending messages too quickly. Please wait a moment.';
    return new ApiError(response.status, detail);
  }

  async function api(path, options = {}) {
    const response = await fetch(path, {
      ...options,
      headers: { Accept: 'application/json', ...(options.headers || {}) },
    });
    if (!response.ok) throw await toApiError(response);
    return response.status === 204 ? null : response.json();
  }

  async function createSession() {
    const session = await api('/api/chat/sessions', { method: 'POST' });
    state.sessionId = session.sessionId;
    storage.set(session.sessionId);
    setRoute(null);
    return session;
  }

  // ---------- Rendering ----------
  function escapeHtml(text) {
    return text.replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  }

  /** Small, safe Markdown subset: code blocks, inline code, bold, lists, paragraphs. */
  function renderMarkdown(text) {
    const blocks = [];
    let html = escapeHtml(text).replace(/```[\w-]*\n?([\s\S]*?)```/g, (_, code) => {
      blocks.push(`<pre><code>${code.replace(/\n$/, '')}</code></pre>`);
      return `\u0000${blocks.length - 1}\u0000`;
    });

    html = html
      .replace(/`([^`\n]+)`/g, '<code>$1</code>')
      .replace(/\*\*([^*\n]+)\*\*/g, '<strong>$1</strong>');

    const out = [];
    let list = null;
    const closeList = () => {
      if (list) { out.push(`</${list}>`); list = null; }
    };

    for (const line of html.split('\n')) {
      const bullet = line.match(/^\s*[-*]\s+(.*)$/);
      const numbered = line.match(/^\s*\d+[.)]\s+(.*)$/);
      if (bullet || numbered) {
        const type = bullet ? 'ul' : 'ol';
        if (list !== type) { closeList(); out.push(numbered ? `<ol start="${parseInt(line, 10)}">` : '<ul>'); list = type; }
        out.push(`<li>${(bullet || numbered)[1]}</li>`);
      } else if (line.trim() === '') {
        closeList();
      } else {
        closeList();
        out.push(`<p>${line}</p>`);
      }
    }
    closeList();

    return out.join('').replace(/\u0000(\d+)\u0000/g, (_, i) => blocks[Number(i)]);
  }

  function formatTime(date) {
    return date.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  }

  function scrollToBottom() {
    els.messages.scrollTop = els.messages.scrollHeight;
  }

  function addMessage(role, text, timestamp = new Date()) {
    els.emptyState.hidden = true;

    const wrapper = document.createElement('div');
    wrapper.className = `message ${role}`;

    const bubble = document.createElement('div');
    bubble.className = 'bubble';
    if (role === 'user') bubble.textContent = text;
    else bubble.innerHTML = renderMarkdown(text);

    const meta = document.createElement('div');
    meta.className = 'meta';
    meta.textContent = `${role === 'user' ? 'You' : 'Assistant'} · ${formatTime(timestamp)}`;

    wrapper.append(bubble, meta);
    els.messages.append(wrapper);
    scrollToBottom();
    return { wrapper, bubble };
  }

  function addPendingAssistant() {
    const { bubble } = addMessage('assistant', '');
    bubble.innerHTML = '<span class="typing" aria-label="Assistant is typing"><span></span><span></span><span></span></span>';
    return bubble;
  }

  function clearMessages() {
    for (const node of [...els.messages.children]) {
      if (node !== els.emptyState) node.remove();
    }
    els.emptyState.hidden = false;
  }

  function setRoute(route) {
    els.routeBadge.hidden = !route || route === 'General';
    els.routeBadge.textContent = route ? `Routed to ${route}` : '';
  }

  function showError(message) {
    els.error.textContent = message;
    els.error.hidden = false;
  }

  function hideError() {
    els.error.hidden = true;
  }

  function setBusy(busy) {
    state.busy = busy;
    els.input.disabled = busy;
    els.newChat.disabled = busy;
    updateComposer();
  }

  function updateComposer() {
    const length = els.input.value.length;
    els.counter.textContent = `${length} / ${MAX_LENGTH}`;
    els.counter.classList.toggle('near-limit', length > MAX_LENGTH * 0.9);
    els.send.disabled = state.busy || els.input.value.trim() === '' || length > MAX_LENGTH;

    els.input.style.height = 'auto';
    els.input.style.height = `${els.input.scrollHeight}px`;
  }

  // ---------- Chat ----------
  async function streamReply(text, bubble) {
    const response = await fetch(`/api/chat/sessions/${state.sessionId}/stream`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', Accept: 'text/event-stream' },
      body: JSON.stringify({ message: text }),
    });
    if (!response.ok) throw await toApiError(response);

    let answer = '';
    let failure = null;
    let renderQueued = false;

    const render = () => {
      renderQueued = false;
      bubble.innerHTML = renderMarkdown(answer);
      scrollToBottom();
    };

    const parser = window.SseParser.createSseParser((evt) => {
      let data;
      try { data = JSON.parse(evt.data); } catch { return; }

      if (evt.event === 'token') {
        answer += data.text;
        if (!renderQueued) { renderQueued = true; requestAnimationFrame(render); }
      } else if (evt.event === 'done') {
        setRoute(data.route);
      } else if (evt.event === 'error') {
        failure = data.message || 'The assistant could not answer.';
      }
    });

    const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
    for (;;) {
      const { value, done } = await reader.read();
      if (done) break;
      parser.push(value);
    }
    parser.flush();
    render();

    if (failure) throw new ApiError(502, failure);
    if (!answer) throw new ApiError(502, 'The assistant returned an empty answer.');
  }

  async function sendMessage(text) {
    if (state.busy) return;
    hideError();
    setBusy(true);

    addMessage('user', text);
    els.input.value = '';
    updateComposer();
    const bubble = addPendingAssistant();

    try {
      if (!state.sessionId) await createSession();
      try {
        await streamReply(text, bubble);
      } catch (err) {
        // Session expired on the server: start a new one and retry once.
        if (err instanceof ApiError && err.status === 404) {
          await createSession();
          await streamReply(text, bubble);
        } else {
          throw err;
        }
      }
    } catch (err) {
      bubble.classList.add('failed');
      bubble.textContent = 'Sorry, something went wrong.';
      showError(err instanceof ApiError ? err.message : 'Could not reach the server. Please check your connection.');
    } finally {
      setBusy(false);
      els.input.focus();
    }
  }

  async function startNewChat() {
    const previous = state.sessionId;
    state.sessionId = null;
    storage.clear();
    clearMessages();
    hideError();
    setRoute(null);

    if (previous) {
      api(`/api/chat/sessions/${previous}`, { method: 'DELETE' }).catch(() => { /* already gone */ });
    }
    try {
      await createSession();
    } catch (err) {
      showError(err.message || 'Could not start a new chat.');
    }
    els.input.focus();
  }

  async function restoreSession() {
    const saved = storage.get();
    if (!saved) return createSession();

    try {
      const session = await api(`/api/chat/sessions/${saved}`);
      state.sessionId = session.sessionId;
      for (const m of session.messages) addMessage(m.role, m.content, new Date(m.timestamp));
      setRoute(session.route);
    } catch (err) {
      if (err instanceof ApiError && err.status === 404) return createSession();
      throw err;
    }
  }

  async function loadProvider() {
    try {
      const health = await api('/health');
      const mock = health.aiProvider === 'mock';
      els.providerBadge.textContent = mock ? 'Mock mode' : 'OpenAI';
      els.providerBadge.classList.toggle('badge-mock', mock);
      els.providerBadge.title = mock ? 'No OpenAI API key configured — answers are placeholders' : 'Connected to OpenAI';
    } catch {
      els.providerBadge.textContent = 'Offline';
    }
  }

  // ---------- Events ----------
  els.form.addEventListener('submit', (event) => {
    event.preventDefault();
    const text = els.input.value.trim();
    if (text && text.length <= MAX_LENGTH) sendMessage(text);
  });

  els.input.addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
      event.preventDefault();
      els.form.requestSubmit();
    }
  });

  els.input.addEventListener('input', updateComposer);
  els.newChat.addEventListener('click', startNewChat);

  els.emptyState.addEventListener('click', (event) => {
    const chip = event.target.closest('[data-prompt]');
    if (chip) sendMessage(chip.dataset.prompt);
  });

  // ---------- Start ----------
  updateComposer();
  loadProvider();
  restoreSession().catch(() => showError('Could not connect to the support service. Is the backend running?'));
})();

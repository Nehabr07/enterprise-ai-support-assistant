# Enterprise AI Support Assistant

An AI-powered support chatbot for internal enterprise help desks (IT, HR, Billing).
An **ASP.NET Core Web API** handles sessions, query routing, validation and the **OpenAI API**;
a **Node.js gateway** serves a **JavaScript** chat UI that streams answers token by token.

![Chat UI](docs/screenshot.png)

**Stack:** C# · ASP.NET Core 8 Web API · OpenAI Chat Completions API · REST · Server-Sent Events · Node.js · vanilla JavaScript · xUnit · node:test · GitHub Actions

---

## Features

| Area | What it does |
|---|---|
| **OpenAI integration** | Calls the Chat Completions REST API through a typed `HttpClient` (no SDK), in both buffered and **streaming** (SSE) mode. |
| **Context-aware answers** | Each session keeps its history; the last *N* messages are sent as context so follow-up questions work. |
| **Chat routing** | Every query is routed to a department (IT Support, HR, Billing) by keyword scoring, and answered with that department's system prompt. Follow-ups without keywords stay in the current route. Routes are configured in `appsettings.json`. |
| **Session management** | Thread-safe in-memory store with sliding expiry (TTL), a capacity limit and a background cleanup service. One in-flight question per session. |
| **Input-validation middleware** | Rejects bad requests *before* they reach the controller or OpenAI: invalid session id, wrong content type, oversized body, invalid JSON, missing/empty/too-long message, control characters. Returns RFC 7807 Problem Details. |
| **Validation metrics** | `GET /api/metrics/validation` reports accepted vs. rejected requests and the rejection reasons, so the effect of validation can be measured. |
| **Rate limiting** | Fixed-window limit per client IP using ASP.NET Core's built-in rate limiter. |
| **Resilience** | A failed AI call never leaves a half-saved turn; provider errors map to `502`, timeouts to `504`; a client disconnect cancels the upstream OpenAI call. |
| **Mock mode** | With no API key, a mock provider is used, so the whole app runs for free. |
| **Chat UI** | Streaming rendering, safe Markdown subset, routing badge, suggestion chips, session restore after reload, auto-retry when a session has expired, dark mode, strict Content-Security-Policy. |

## Architecture

```mermaid
flowchart LR
    B[Browser<br/>JavaScript chat UI] -->|HTTP / SSE| G[Node.js gateway<br/>static files + reverse proxy]
    G -->|/api, /health| R[Rate limiter]
    subgraph API[ASP.NET Core Web API]
        R --> V[Validation middleware]
        V --> C[ChatController<br/>REST endpoints]
        C --> O[ChatOrchestrator]
        O --> Q[QueryRouter]
        O --> S[(Session store)]
    end
    O -->|HTTPS| AI[OpenAI<br/>Chat Completions API]
```

Request flow for one question:

1. The browser `POST`s the message to `/api/chat/sessions/{id}/stream` on the Node.js gateway.
2. The gateway adds `X-Request-Id` / `X-Forwarded-For` and pipes the request to the API, unbuffered.
3. The rate limiter and validation middleware reject abusive or malformed requests early.
4. `ChatOrchestrator` routes the query, builds the prompt (department system prompt + recent history + question) and calls OpenAI with `stream: true`.
5. Tokens are relayed as SSE `token` events back through the gateway; a final `done` event carries the route.
6. Only after the answer completes is the question/answer pair saved to the session.

## Project structure

```
backend/
  src/EnterpriseSupportAssistant.Api/
    Controllers/ChatController.cs           REST endpoints + SSE streaming
    Middleware/RequestValidationMiddleware.cs
    Middleware/ValidationMetrics.cs
    Services/ChatOrchestrator.cs             one chat turn, end to end
    Services/QueryRouter.cs                  department routing
    Services/InMemorySessionStore.cs         sessions with TTL
    Services/OpenAIChatCompletionService.cs  OpenAI REST client
    Services/MockChatCompletionService.cs    free local mode
    Settings/                                strongly typed options
    Program.cs, appsettings.json
  tests/EnterpriseSupportAssistant.Api.Tests/  xUnit tests
  requests.http                              ready-made API calls
frontend/
  server.js                                  Node.js gateway (no dependencies)
  public/index.html, app.js, sse.js, styles.css
  test/                                      node:test tests
.github/workflows/ci.yml                     build + test on every push
```

## Getting started

**Prerequisites:** [.NET 8 SDK](https://dotnet.microsoft.com/download) and [Node.js 18+](https://nodejs.org).

### 1. Start the API

```bash
cd backend/src/EnterpriseSupportAssistant.Api
dotnet run
```

It listens on `http://localhost:5080` and starts in **mock mode**.

To use OpenAI, store your key as a user secret (kept out of the repository), then restart:

```bash
dotnet user-secrets set "OpenAI:ApiKey" "sk-..."
```

Or use an environment variable: `OpenAI__ApiKey=sk-...`. The model is set in `appsettings.json` (`OpenAI:Model`, default `gpt-4o-mini`).

### 2. Start the UI

```bash
cd frontend
npm start
```

Open <http://localhost:3000>. Set `PORT` or `BACKEND_URL` to change the defaults.

### 3. Run the tests

```bash
dotnet test backend/tests/EnterpriseSupportAssistant.Api.Tests
cd frontend && npm test
```

## API

| Method | Endpoint | Description |
|---|---|---|
| `POST` | `/api/chat/sessions` | Create a session → `201` `{ sessionId, route, createdAt, expiresAt }` |
| `GET` | `/api/chat/sessions/{id}` | Session details and message history |
| `DELETE` | `/api/chat/sessions/{id}` | End a session → `204` |
| `POST` | `/api/chat/sessions/{id}/messages` | Send `{ "message": "..." }`, get the full answer `{ reply, route, model, totalTokens }` |
| `POST` | `/api/chat/sessions/{id}/stream` | Same, streamed as SSE: `token` events, then `done` or `error` |
| `GET` | `/api/metrics/validation` | Accepted / rejected request counts and reasons |
| `GET` | `/health` | Status, AI provider (`openai` or `mock`), active sessions |

Errors use [RFC 7807 Problem Details](https://www.rfc-editor.org/rfc/rfc7807), e.g.:

```json
{
  "status": 400,
  "title": "Request validation failed",
  "detail": "The message must not be empty.",
  "reason": "empty_message",
  "traceId": "0HN..."
}
```

`backend/requests.http` contains every call ready to run from VS Code (REST Client), Visual Studio or Rider.

## Configuration

All settings live in `appsettings.json` and can be overridden by environment variables (`Section__Key`).

| Setting | Default | Meaning |
|---|---|---|
| `OpenAI:ApiKey` | empty | Empty = mock mode |
| `OpenAI:Model` | `gpt-4o-mini` | Chat model |
| `Chat:SessionTtlMinutes` | 30 | Idle time before a session expires |
| `Chat:MaxContextMessages` | 20 | History messages sent as context |
| `Chat:MaxMessageLength` | 4000 | Max characters per message |
| `Chat:MaxRequestBodyBytes` | 16384 | Max request body size |
| `Chat:Routes` | IT, HR, Billing | Departments, keywords and system prompts |
| `RateLimiting:ChatRequestsPerMinute` | 60 | Per client IP |

## Production notes

- **Scaling out:** the session store is in memory, so it serves one instance. For several instances, implement `ISessionStore` with Redis or a database.
- **Authentication:** add JWT / Entra ID authentication before exposing the API, and protect `/api/metrics/validation`.
- **Forwarded headers:** the API trusts `X-Forwarded-For` only from loopback (the local gateway). Configure `KnownProxies` if the gateway runs on another host.
- **Routing:** keyword routing is simple and predictable; it could be replaced by an embedding- or LLM-based classifier behind the same `QueryRouter` interface.

## License

MIT

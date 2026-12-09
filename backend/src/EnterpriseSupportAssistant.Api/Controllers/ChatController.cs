using System.Text.Json;
using EnterpriseSupportAssistant.Api.Models;
using EnterpriseSupportAssistant.Api.Services;
using EnterpriseSupportAssistant.Api.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace EnterpriseSupportAssistant.Api.Controllers;

/// <summary>REST API for chat sessions and messages.</summary>
[ApiController]
[Route("api/chat/sessions")]
[EnableRateLimiting(RateLimitPolicies.Chat)]
public sealed class ChatController : ControllerBase
{
    private static readonly JsonSerializerOptions SseJson = new(JsonSerializerDefaults.Web);

    private readonly ISessionStore _sessions;
    private readonly ChatOrchestrator _orchestrator;
    private readonly ChatOptions _options;
    private readonly ILogger<ChatController> _logger;

    public ChatController(
        ISessionStore sessions,
        ChatOrchestrator orchestrator,
        IOptions<ChatOptions> options,
        ILogger<ChatController> logger)
    {
        _sessions = sessions;
        _orchestrator = orchestrator;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Starts a new conversation.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(SessionResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public ActionResult<SessionResponse> CreateSession()
    {
        var session = _sessions.Create();
        if (session is null)
        {
            return Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Session capacity reached",
                detail: "Too many active sessions. Please try again shortly.");
        }

        var response = new SessionResponse(session.Id, session.Route, session.CreatedAt, ExpiresAt(session));
        return CreatedAtAction(nameof(GetSession), new { id = session.Id }, response);
    }

    /// <summary>Returns a conversation and its message history.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(SessionDetailsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public ActionResult<SessionDetailsResponse> GetSession(Guid id)
    {
        if (!_sessions.TryGet(id, out var session))
        {
            return SessionNotFound(id);
        }

        var messages = session.Snapshot()
            .Select(m => new MessageDto(m.Role.ToString().ToLowerInvariant(), m.Content, m.Timestamp))
            .ToList();

        return Ok(new SessionDetailsResponse(session.Id, session.Route, session.CreatedAt, ExpiresAt(session), messages));
    }

    /// <summary>Ends a conversation.</summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public IActionResult DeleteSession(Guid id) => _sessions.Remove(id) ? NoContent() : SessionNotFound(id);

    /// <summary>Sends a message and returns the full answer in one response.</summary>
    [HttpPost("{id:guid}/messages")]
    [ProducesResponseType(typeof(ChatReplyResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<ChatReplyResponse>> SendMessage(
        Guid id,
        [FromBody] SendMessageRequest request,
        CancellationToken cancellationToken)
    {
        if (!_sessions.TryGet(id, out var session))
        {
            return SessionNotFound(id);
        }

        try
        {
            var reply = await _orchestrator.SendAsync(session, request.Message, cancellationToken);
            return Ok(new ChatReplyResponse(id, reply.Route, reply.Content, reply.Model, reply.TotalTokens));
        }
        catch (UpstreamServiceException ex)
        {
            _logger.LogWarning(ex, "AI provider error for session {SessionId}", id);
            return Problem(
                statusCode: StatusCodes.Status502BadGateway,
                title: "AI service unavailable",
                detail: "The AI provider returned an error. Please try again.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Problem(
                statusCode: StatusCodes.Status504GatewayTimeout,
                title: "AI service timeout",
                detail: "The AI provider did not respond in time.");
        }
    }

    /// <summary>
    /// Sends a message and streams the answer as Server-Sent Events:
    /// <c>token</c> events with text chunks, then <c>done</c> (or <c>error</c>).
    /// </summary>
    [HttpPost("{id:guid}/stream")]
    public async Task<IActionResult> StreamMessage(
        Guid id,
        [FromBody] SendMessageRequest request,
        CancellationToken cancellationToken)
    {
        if (!_sessions.TryGet(id, out var session))
        {
            return SessionNotFound(id);
        }

        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";

        try
        {
            await foreach (var chunk in _orchestrator.StreamAsync(session, request.Message, cancellationToken))
            {
                await WriteEventAsync("token", new { text = chunk }, cancellationToken);
            }

            await WriteEventAsync("done", new { sessionId = id, route = session.Route }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("Client disconnected from stream for session {SessionId}", id);
        }
        catch (Exception ex) when (ex is UpstreamServiceException or TaskCanceledException or HttpRequestException)
        {
            _logger.LogWarning(ex, "Streaming failed for session {SessionId}", id);
            await WriteEventAsync(
                "error",
                new { message = "The AI service is temporarily unavailable. Please try again." },
                CancellationToken.None);
        }

        return new EmptyResult();
    }

    private async Task WriteEventAsync(string eventName, object data, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(data, SseJson);
        await Response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", cancellationToken);
        await Response.Body.FlushAsync(cancellationToken);
    }

    private DateTimeOffset ExpiresAt(ChatSession session) => session.LastActivity + _options.SessionTtl;

    private ObjectResult SessionNotFound(Guid id) => Problem(
        statusCode: StatusCodes.Status404NotFound,
        title: "Session not found",
        detail: $"Session {id} does not exist or has expired.");
}

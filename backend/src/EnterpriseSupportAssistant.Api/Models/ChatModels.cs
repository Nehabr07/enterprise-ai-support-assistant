namespace EnterpriseSupportAssistant.Api.Models;

public enum ChatRole
{
    System,
    User,
    Assistant
}

/// <summary>A single message in a conversation.</summary>
public sealed record ChatMessage(ChatRole Role, string Content, DateTimeOffset Timestamp);

/// <summary>The result of one call to the language model.</summary>
public sealed record CompletionResult(string Content, string Model, int? TotalTokens);

/// <summary>The outcome of one chat turn, returned by the orchestrator.</summary>
public sealed record ChatReply(string Route, string Content, string Model, int? TotalTokens);

// ---- API contracts ----

public sealed record SendMessageRequest(string Message);

public sealed record SessionResponse(Guid SessionId, string Route, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

public sealed record MessageDto(string Role, string Content, DateTimeOffset Timestamp);

public sealed record SessionDetailsResponse(
    Guid SessionId,
    string Route,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<MessageDto> Messages);

public sealed record ChatReplyResponse(Guid SessionId, string Route, string Reply, string Model, int? TotalTokens);

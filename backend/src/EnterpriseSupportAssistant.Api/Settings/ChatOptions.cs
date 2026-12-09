namespace EnterpriseSupportAssistant.Api.Settings;

/// <summary>Settings for sessions, validation limits and query routing (section "Chat").</summary>
public sealed class ChatOptions
{
    public const string SectionName = "Chat";

    /// <summary>A session expires after this many minutes without activity.</summary>
    public int SessionTtlMinutes { get; set; } = 30;

    /// <summary>Upper bound on concurrent in-memory sessions.</summary>
    public int MaxSessions { get; set; } = 10_000;

    /// <summary>How many previous messages are sent to the model as context.</summary>
    public int MaxContextMessages { get; set; } = 20;

    public int MaxMessageLength { get; set; } = 4000;

    public int MaxRequestBodyBytes { get; set; } = 16 * 1024;

    public string DefaultRoute { get; set; } = "General";

    public string DefaultSystemPrompt { get; set; } =
        "You are a helpful enterprise support assistant. Answer clearly and concisely. " +
        "If you are not sure, say so and suggest contacting the relevant team.";

    public List<RouteOptions> Routes { get; set; } = new();

    public TimeSpan SessionTtl => TimeSpan.FromMinutes(SessionTtlMinutes);
}

/// <summary>A support department that queries can be routed to.</summary>
public sealed class RouteOptions
{
    public string Name { get; set; } = string.Empty;

    public string SystemPrompt { get; set; } = string.Empty;

    public List<string> Keywords { get; set; } = new();
}

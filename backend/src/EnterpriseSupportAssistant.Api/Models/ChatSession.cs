namespace EnterpriseSupportAssistant.Api.Models;

/// <summary>
/// A conversation held in memory. Message access is thread-safe; <see cref="TurnLock"/>
/// makes sure only one question per session is sent to the model at a time.
/// </summary>
public sealed class ChatSession
{
    private readonly List<ChatMessage> _messages = new();
    private readonly object _gate = new();
    private DateTimeOffset _lastActivity;

    public ChatSession(Guid id, DateTimeOffset createdAt, string route)
    {
        Id = id;
        CreatedAt = createdAt;
        _lastActivity = createdAt;
        Route = route;
    }

    public Guid Id { get; }

    public DateTimeOffset CreatedAt { get; }

    /// <summary>The support route (department) the conversation is currently in.</summary>
    public string Route { get; set; }

    public SemaphoreSlim TurnLock { get; } = new(1, 1);

    public DateTimeOffset LastActivity
    {
        get { lock (_gate) return _lastActivity; }
    }

    public void Touch(DateTimeOffset now)
    {
        lock (_gate) _lastActivity = now;
    }

    public bool IsExpired(DateTimeOffset now, TimeSpan ttl) => now - LastActivity > ttl;

    /// <summary>Stores a completed question-and-answer pair.</summary>
    public void AppendTurn(ChatMessage user, ChatMessage assistant, DateTimeOffset now)
    {
        lock (_gate)
        {
            _messages.Add(user);
            _messages.Add(assistant);
            _lastActivity = now;
        }
    }

    public IReadOnlyList<ChatMessage> Snapshot()
    {
        lock (_gate) return _messages.ToList();
    }

    /// <summary>Returns the newest <paramref name="max"/> messages, oldest first.</summary>
    public IReadOnlyList<ChatMessage> Recent(int max)
    {
        lock (_gate)
        {
            var skip = Math.Max(0, _messages.Count - Math.Max(0, max));
            return _messages.Skip(skip).ToList();
        }
    }
}

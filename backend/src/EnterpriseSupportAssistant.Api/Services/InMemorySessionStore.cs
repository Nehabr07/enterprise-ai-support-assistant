using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using EnterpriseSupportAssistant.Api.Models;
using EnterpriseSupportAssistant.Api.Settings;
using Microsoft.Extensions.Options;

namespace EnterpriseSupportAssistant.Api.Services;

/// <summary>
/// Thread-safe session store for a single API instance. To run several instances behind a
/// load balancer, swap this for a distributed implementation (e.g. Redis) of <see cref="ISessionStore"/>.
/// </summary>
public sealed class InMemorySessionStore : ISessionStore
{
    private readonly ConcurrentDictionary<Guid, ChatSession> _sessions = new();
    private readonly ChatOptions _options;
    private readonly TimeProvider _time;

    public InMemorySessionStore(IOptions<ChatOptions> options, TimeProvider time)
    {
        _options = options.Value;
        _time = time;
    }

    public int Count => _sessions.Count;

    public ChatSession? Create()
    {
        if (_sessions.Count >= _options.MaxSessions)
        {
            RemoveExpired();
            if (_sessions.Count >= _options.MaxSessions)
            {
                return null;
            }
        }

        var session = new ChatSession(Guid.NewGuid(), _time.GetUtcNow(), _options.DefaultRoute);
        _sessions[session.Id] = session;
        return session;
    }

    public bool TryGet(Guid id, [NotNullWhen(true)] out ChatSession? session)
    {
        var now = _time.GetUtcNow();
        if (_sessions.TryGetValue(id, out var found))
        {
            if (found.IsExpired(now, _options.SessionTtl))
            {
                _sessions.TryRemove(id, out _);
            }
            else
            {
                found.Touch(now);
                session = found;
                return true;
            }
        }

        session = null;
        return false;
    }

    public bool Remove(Guid id) => _sessions.TryRemove(id, out _);

    public int RemoveExpired()
    {
        var now = _time.GetUtcNow();
        var removed = 0;
        foreach (var (id, session) in _sessions)
        {
            if (session.IsExpired(now, _options.SessionTtl) && _sessions.TryRemove(id, out _))
            {
                removed++;
            }
        }

        return removed;
    }
}

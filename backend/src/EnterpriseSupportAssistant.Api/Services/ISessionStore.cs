using System.Diagnostics.CodeAnalysis;
using EnterpriseSupportAssistant.Api.Models;

namespace EnterpriseSupportAssistant.Api.Services;

public interface ISessionStore
{
    /// <summary>Creates a session, or returns null when capacity is reached.</summary>
    ChatSession? Create();

    /// <summary>Finds an active session and refreshes its expiry.</summary>
    bool TryGet(Guid id, [NotNullWhen(true)] out ChatSession? session);

    bool Remove(Guid id);

    /// <summary>Removes expired sessions and returns how many were removed.</summary>
    int RemoveExpired();

    int Count { get; }
}

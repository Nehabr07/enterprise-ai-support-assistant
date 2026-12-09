using EnterpriseSupportAssistant.Api.Services;
using Microsoft.Extensions.Options;

namespace EnterpriseSupportAssistant.Api.Tests;

public class InMemorySessionStoreTests
{
    private readonly ManualTimeProvider _time = new();
    private readonly InMemorySessionStore _store;

    public InMemorySessionStoreTests()
    {
        _store = new InMemorySessionStore(Options.Create(TestOptions.Chat()), _time);
    }

    [Fact]
    public void Create_ThenTryGet_ReturnsSameSession()
    {
        var session = _store.Create();

        Assert.NotNull(session);
        Assert.True(_store.TryGet(session.Id, out var found));
        Assert.Same(session, found);
        Assert.Equal("General", found.Route);
    }

    [Fact]
    public void TryGet_ReturnsFalse_AfterTtlExpires()
    {
        var session = _store.Create()!;

        _time.Advance(TimeSpan.FromMinutes(31));

        Assert.False(_store.TryGet(session.Id, out _));
        Assert.Equal(0, _store.Count);
    }

    [Fact]
    public void TryGet_RefreshesExpiry()
    {
        var session = _store.Create()!;

        _time.Advance(TimeSpan.FromMinutes(20));
        Assert.True(_store.TryGet(session.Id, out _));
        _time.Advance(TimeSpan.FromMinutes(20));

        Assert.True(_store.TryGet(session.Id, out _));
    }

    [Fact]
    public void Create_ReturnsNull_WhenCapacityReached()
    {
        for (var i = 0; i < 3; i++)
        {
            Assert.NotNull(_store.Create());
        }

        Assert.Null(_store.Create());
    }

    [Fact]
    public void Create_FreesExpiredSessions_WhenAtCapacity()
    {
        for (var i = 0; i < 3; i++)
        {
            _store.Create();
        }

        _time.Advance(TimeSpan.FromHours(1));

        Assert.NotNull(_store.Create());
        Assert.Equal(1, _store.Count);
    }

    [Fact]
    public void Remove_DeletesSession()
    {
        var session = _store.Create()!;

        Assert.True(_store.Remove(session.Id));
        Assert.False(_store.TryGet(session.Id, out _));
    }
}

using EnterpriseSupportAssistant.Api.Models;
using EnterpriseSupportAssistant.Api.Services;
using Microsoft.Extensions.Options;

namespace EnterpriseSupportAssistant.Api.Tests;

public class ChatOrchestratorTests
{
    private readonly ManualTimeProvider _time = new();
    private readonly FakeCompletionService _ai = new();
    private readonly InMemorySessionStore _store;
    private readonly ChatOrchestrator _orchestrator;

    public ChatOrchestratorTests()
    {
        var options = Options.Create(TestOptions.Chat());
        _store = new InMemorySessionStore(options, _time);
        _orchestrator = new ChatOrchestrator(_ai, new QueryRouter(options), options, _time);
    }

    [Fact]
    public async Task SendAsync_RoutesQuery_AndStoresTurn()
    {
        var session = _store.Create()!;

        var reply = await _orchestrator.SendAsync(session, "  My VPN is down  ", CancellationToken.None);

        Assert.Equal("IT Support", reply.Route);
        Assert.Equal("IT Support", session.Route);

        var prompt = Assert.Single(_ai.Prompts);
        Assert.Equal(ChatRole.System, prompt[0].Role);
        Assert.Equal("it prompt", prompt[0].Content);
        Assert.Equal("My VPN is down", prompt[prompt.Count - 1].Content);

        var history = session.Snapshot();
        Assert.Equal(2, history.Count);
        Assert.Equal(ChatRole.User, history[0].Role);
        Assert.Equal(ChatRole.Assistant, history[1].Role);
    }

    [Fact]
    public async Task SendAsync_LimitsContextWindow()
    {
        var session = _store.Create()!;
        for (var i = 0; i < 5; i++)
        {
            await _orchestrator.SendAsync(session, $"question {i}", CancellationToken.None);
        }

        var lastPrompt = _ai.Prompts[^1];

        // system + MaxContextMessages (4) + new question
        Assert.Equal(6, lastPrompt.Count);
        Assert.Equal("question 4", lastPrompt[lastPrompt.Count - 1].Content);
    }

    [Fact]
    public async Task SendAsync_DoesNotStoreTurn_WhenProviderFails()
    {
        var session = _store.Create()!;
        _ai.Fail = true;

        await Assert.ThrowsAsync<UpstreamServiceException>(() =>
            _orchestrator.SendAsync(session, "hello", CancellationToken.None));

        Assert.Empty(session.Snapshot());
        Assert.Equal(1, session.TurnLock.CurrentCount); // lock released
    }

    [Fact]
    public async Task StreamAsync_YieldsChunks_AndStoresFullAnswer()
    {
        var session = _store.Create()!;
        _ai.Answer = "Please restart the router";

        var chunks = new List<string>();
        await foreach (var chunk in _orchestrator.StreamAsync(session, "refund for my invoice"))
        {
            chunks.Add(chunk);
        }

        Assert.Equal(4, chunks.Count);
        Assert.Equal("Billing", session.Route);
        Assert.Equal("Please restart the router ", session.Snapshot()[1].Content);
    }
}

using System.Runtime.CompilerServices;
using EnterpriseSupportAssistant.Api.Models;
using EnterpriseSupportAssistant.Api.Services;
using EnterpriseSupportAssistant.Api.Settings;

namespace EnterpriseSupportAssistant.Api.Tests;

/// <summary>A clock the tests can move forward by hand.</summary>
public sealed class ManualTimeProvider : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>Records the prompts it receives and returns a fixed answer, or fails on request.</summary>
public sealed class FakeCompletionService : IChatCompletionService
{
    public List<IReadOnlyList<ChatMessage>> Prompts { get; } = new();

    public string Answer { get; set; } = "Fake answer";

    public bool Fail { get; set; }

    public Task<CompletionResult> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken)
    {
        Prompts.Add(messages);
        if (Fail)
        {
            throw new UpstreamServiceException(500, "boom");
        }

        return Task.FromResult(new CompletionResult(Answer, "fake-model", 42));
    }

    public async IAsyncEnumerable<string> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Prompts.Add(messages);
        if (Fail)
        {
            throw new UpstreamServiceException(500, "boom");
        }

        foreach (var part in Answer.Split(' '))
        {
            await Task.Yield();
            yield return part + " ";
        }
    }
}

public static class TestOptions
{
    public static ChatOptions Chat() => new()
    {
        SessionTtlMinutes = 30,
        MaxSessions = 3,
        MaxContextMessages = 4,
        MaxMessageLength = 100,
        MaxRequestBodyBytes = 1024,
        DefaultRoute = "General",
        DefaultSystemPrompt = "general prompt",
        Routes =
        {
            new RouteOptions { Name = "IT Support", SystemPrompt = "it prompt", Keywords = { "vpn", "password", "laptop" } },
            new RouteOptions { Name = "HR", SystemPrompt = "hr prompt", Keywords = { "leave", "payroll", "holiday" } },
            new RouteOptions { Name = "Billing", SystemPrompt = "billing prompt", Keywords = { "invoice", "refund" } }
        }
    };
}

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using EnterpriseSupportAssistant.Api.Models;

namespace EnterpriseSupportAssistant.Api.Services;

/// <summary>
/// Used when no OpenAI API key is configured, so the whole app can be run and
/// demonstrated without an account or any cost.
/// </summary>
public sealed class MockChatCompletionService : IChatCompletionService
{
    public Task<CompletionResult> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken)
        => Task.FromResult(new CompletionResult(BuildReply(messages), "mock", null));

    public async IAsyncEnumerable<string> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var word in Regex.Split(BuildReply(messages), @"(?<=\s)"))
        {
            if (word.Length == 0)
            {
                continue;
            }

            await Task.Delay(25, cancellationToken);
            yield return word;
        }
    }

    private static string BuildReply(IReadOnlyList<ChatMessage> messages)
    {
        var question = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Content ?? string.Empty;
        if (question.Length > 200)
        {
            question = question[..200] + "…";
        }

        var history = messages.Count(m => m.Role != ChatRole.System) - 1;

        return "**Mock mode** — no OpenAI API key is configured, so this is a placeholder answer.\n\n" +
               $"You asked: \"{question}\"\n\n" +
               $"This session has {history} earlier message(s) of context. " +
               "Set `OpenAI:ApiKey` (see the README) to get real answers.";
    }
}

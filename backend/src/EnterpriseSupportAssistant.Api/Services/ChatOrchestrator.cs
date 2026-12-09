using System.Runtime.CompilerServices;
using System.Text;
using EnterpriseSupportAssistant.Api.Models;
using EnterpriseSupportAssistant.Api.Settings;
using Microsoft.Extensions.Options;

namespace EnterpriseSupportAssistant.Api.Services;

/// <summary>
/// Runs one chat turn: routes the query, builds the context window, calls the model
/// and stores the result. A turn is only saved after the model answers successfully,
/// so a failed call never leaves a question without an answer in the history.
/// </summary>
public sealed class ChatOrchestrator
{
    private readonly IChatCompletionService _completions;
    private readonly QueryRouter _router;
    private readonly ChatOptions _options;
    private readonly TimeProvider _time;

    public ChatOrchestrator(
        IChatCompletionService completions,
        QueryRouter router,
        IOptions<ChatOptions> options,
        TimeProvider time)
    {
        _completions = completions;
        _router = router;
        _options = options.Value;
        _time = time;
    }

    public async Task<ChatReply> SendAsync(ChatSession session, string userMessage, CancellationToken cancellationToken)
    {
        await session.TurnLock.WaitAsync(cancellationToken);
        try
        {
            var turn = PrepareTurn(session, userMessage);
            var result = await _completions.CompleteAsync(turn.Prompt, cancellationToken);
            Commit(session, turn, result.Content);
            return new ChatReply(turn.Route.Name, result.Content, result.Model, result.TotalTokens);
        }
        finally
        {
            session.TurnLock.Release();
        }
    }

    public async IAsyncEnumerable<string> StreamAsync(
        ChatSession session,
        string userMessage,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await session.TurnLock.WaitAsync(cancellationToken);
        try
        {
            var turn = PrepareTurn(session, userMessage);
            var answer = new StringBuilder();

            await foreach (var chunk in _completions.StreamAsync(turn.Prompt, cancellationToken))
            {
                answer.Append(chunk);
                yield return chunk;
            }

            Commit(session, turn, answer.ToString());
        }
        finally
        {
            session.TurnLock.Release();
        }
    }

    private PreparedTurn PrepareTurn(ChatSession session, string userMessage)
    {
        var now = _time.GetUtcNow();
        var text = userMessage.Trim();
        var route = _router.Resolve(text, session.Route);

        var prompt = new List<ChatMessage>(_options.MaxContextMessages + 2)
        {
            new(ChatRole.System, route.SystemPrompt, now)
        };
        prompt.AddRange(session.Recent(_options.MaxContextMessages));

        var userTurn = new ChatMessage(ChatRole.User, text, now);
        prompt.Add(userTurn);

        return new PreparedTurn(route, userTurn, prompt);
    }

    private void Commit(ChatSession session, PreparedTurn turn, string answer)
    {
        var now = _time.GetUtcNow();
        session.Route = turn.Route.Name;
        session.AppendTurn(turn.UserMessage, new ChatMessage(ChatRole.Assistant, answer, now), now);
    }

    private sealed record PreparedTurn(RouteDecision Route, ChatMessage UserMessage, IReadOnlyList<ChatMessage> Prompt);
}

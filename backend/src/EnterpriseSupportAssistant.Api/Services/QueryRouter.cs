using EnterpriseSupportAssistant.Api.Settings;
using Microsoft.Extensions.Options;
using RouteOptions = EnterpriseSupportAssistant.Api.Settings.RouteOptions;

namespace EnterpriseSupportAssistant.Api.Services;

public sealed record RouteDecision(string Name, string SystemPrompt);

/// <summary>
/// Routes each query to a support department (IT, HR, Billing, ...) by keyword matching,
/// so the model answers with that department's system prompt.
/// </summary>
public sealed class QueryRouter
{
    private readonly ChatOptions _options;

    public QueryRouter(IOptions<ChatOptions> options)
    {
        _options = options.Value;
    }

    /// <summary>Returns the best-matching route, or null when no keyword matches.</summary>
    public RouteDecision? Classify(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        var text = message.ToLowerInvariant();
        RouteOptions? best = null;
        var bestScore = 0;

        foreach (var route in _options.Routes)
        {
            var score = route.Keywords.Count(keyword =>
                !string.IsNullOrWhiteSpace(keyword) && text.Contains(keyword.ToLowerInvariant()));

            if (score > bestScore)
            {
                best = route;
                bestScore = score;
            }
        }

        return best is null ? null : new RouteDecision(best.Name, best.SystemPrompt);
    }

    /// <summary>
    /// Picks the route for a message. A follow-up with no keywords ("thanks, what next?")
    /// stays in the session's current route.
    /// </summary>
    public RouteDecision Resolve(string message, string currentRoute)
    {
        var match = Classify(message);
        if (match is not null)
        {
            return match;
        }

        var current = _options.Routes.FirstOrDefault(r =>
            string.Equals(r.Name, currentRoute, StringComparison.OrdinalIgnoreCase));

        return current is not null
            ? new RouteDecision(current.Name, current.SystemPrompt)
            : new RouteDecision(_options.DefaultRoute, _options.DefaultSystemPrompt);
    }
}

using EnterpriseSupportAssistant.Api.Services;
using Microsoft.Extensions.Options;

namespace EnterpriseSupportAssistant.Api.Tests;

public class QueryRouterTests
{
    private readonly QueryRouter _router = new(Options.Create(TestOptions.Chat()));

    [Theory]
    [InlineData("My VPN keeps disconnecting", "IT Support")]
    [InlineData("How many holiday days of leave do I have?", "HR")]
    [InlineData("I need a REFUND for invoice 123", "Billing")]
    public void Classify_PicksRouteByKeywords(string message, string expected)
    {
        Assert.Equal(expected, _router.Classify(message)?.Name);
    }

    [Fact]
    public void Classify_ReturnsNull_WhenNothingMatches()
    {
        Assert.Null(_router.Classify("hello there"));
    }

    [Fact]
    public void Classify_PrefersRouteWithMostKeywordHits()
    {
        // one IT keyword (password) vs two HR keywords (payroll, leave)
        Assert.Equal("HR", _router.Classify("password for payroll portal while on leave")?.Name);
    }

    [Fact]
    public void Resolve_KeepsCurrentRoute_ForFollowUpWithoutKeywords()
    {
        var decision = _router.Resolve("thanks, what should I do next?", "Billing");
        Assert.Equal("Billing", decision.Name);
        Assert.Equal("billing prompt", decision.SystemPrompt);
    }

    [Fact]
    public void Resolve_FallsBackToDefault_WhenNoRouteKnown()
    {
        var decision = _router.Resolve("hello", "General");
        Assert.Equal("General", decision.Name);
        Assert.Equal("general prompt", decision.SystemPrompt);
    }
}

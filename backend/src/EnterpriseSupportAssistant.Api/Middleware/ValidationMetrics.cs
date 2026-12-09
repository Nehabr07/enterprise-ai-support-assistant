using System.Collections.Concurrent;

namespace EnterpriseSupportAssistant.Api.Middleware;

/// <summary>
/// Counts how many chat requests were accepted and how many were rejected (and why)
/// before they could reach the AI provider. Exposed at GET /api/metrics/validation.
/// </summary>
public sealed class ValidationMetrics
{
    private readonly ConcurrentDictionary<string, long> _rejectedByReason = new();
    private long _accepted;
    private long _rejected;

    public void RecordAccepted() => Interlocked.Increment(ref _accepted);

    public void RecordRejected(string reason)
    {
        Interlocked.Increment(ref _rejected);
        _rejectedByReason.AddOrUpdate(reason, 1, (_, count) => count + 1);
    }

    public ValidationMetricsSnapshot Snapshot()
    {
        var accepted = Interlocked.Read(ref _accepted);
        var rejected = Interlocked.Read(ref _rejected);
        var total = accepted + rejected;
        var rejectedPercent = total == 0 ? 0 : Math.Round(100.0 * rejected / total, 2);

        return new ValidationMetricsSnapshot(
            total,
            accepted,
            rejected,
            rejectedPercent,
            _rejectedByReason.ToDictionary(pair => pair.Key, pair => pair.Value));
    }
}

public sealed record ValidationMetricsSnapshot(
    long TotalRequests,
    long Accepted,
    long Rejected,
    double RejectedPercent,
    IReadOnlyDictionary<string, long> RejectedByReason);

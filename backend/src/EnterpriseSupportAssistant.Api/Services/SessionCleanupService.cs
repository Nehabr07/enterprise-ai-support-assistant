namespace EnterpriseSupportAssistant.Api.Services;

/// <summary>Removes expired sessions once a minute so memory does not grow without limit.</summary>
public sealed class SessionCleanupService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private readonly ISessionStore _store;
    private readonly ILogger<SessionCleanupService> _logger;

    public SessionCleanupService(ISessionStore store, ILogger<SessionCleanupService> logger)
    {
        _store = store;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var removed = _store.RemoveExpired();
            if (removed > 0)
            {
                _logger.LogInformation("Removed {Count} expired chat sessions; {Active} active", removed, _store.Count);
            }
        }
    }
}

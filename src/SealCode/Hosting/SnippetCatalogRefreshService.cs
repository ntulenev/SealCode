using Abstractions;

namespace SealCode.Hosting;

/// <summary>Checks for snippet changes every thirty minutes after startup.</summary>
internal sealed class SnippetCatalogRefreshService : BackgroundService
{
    /// <summary>Creates the refresh worker.</summary>
    /// <param name="catalog">The initialized singleton catalog.</param>
    /// <param name="timeProvider">The scheduling clock.</param>
    /// <param name="logger">The refresh logger.</param>
    /// <param name="retry">Coalesces requests to retry refreshing a committed revision.</param>
    /// <exception cref="ArgumentNullException">Thrown when a dependency is null.</exception>
    public SnippetCatalogRefreshService(ISnippetCatalog catalog, TimeProvider timeProvider,
        ILogger<SnippetCatalogRefreshService> logger, SnippetRefreshRequest? retry = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _retry = retry ?? new();
        _catalog = catalog;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    protected async override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextCheck = _timeProvider.GetUtcNow().AddMinutes(30);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                var retryPublication = _retry.Take();
                if (!retryPublication && _timeProvider.GetUtcNow() < nextCheck)
                {
                    continue;
                }
                nextCheck = _timeProvider.GetUtcNow().AddMinutes(30);
                try
                {
                    await _catalog.RefreshAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    if (retryPublication)
                    {
                        _retry.Schedule();
                    }
                    // Do not log database exception details, connection strings or authored content.
                    _logger.LogWarning("Snippet catalog refresh failed ({FailureType}); retaining the previous snapshot until the next check.",
                        exception.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
    }

    private readonly SnippetRefreshRequest _retry;
    private readonly ISnippetCatalog _catalog;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SnippetCatalogRefreshService> _logger;
}

namespace SealCode.Hosting;

/// <summary>Coalesces retries when a committed catalog has yet to reach the cache.</summary>
internal sealed class SnippetRefreshRequest
{
    internal void Schedule() => Interlocked.Exchange(ref _pending, 1);

    internal bool Take() => Interlocked.Exchange(ref _pending, 0) != 0;

    private int _pending;
}

using Abstractions;

using Models;

namespace SealCode.Hosting;

/// <summary>Creates rooms through either transport with durable usage accounting.</summary>
internal sealed class TrackedRoomCreator
{
    /// <summary>Captures the shared registry and statistics repository.</summary>
    /// <param name="registry">The registry that publishes recorded rooms.</param>
    /// <param name="statistics">The durable activity repository.</param>
    /// <exception cref="ArgumentNullException">A required dependency is null.</exception>
    public TrackedRoomCreator(IRoomRegistry registry, IUsageEventWriter statistics)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(statistics);
        _registry = registry;
        _statistics = statistics;
    }

    /// <summary>Records creation before returning the room to its creator.</summary>
    /// <param name="name">The requested room name.</param>
    /// <param name="language">The initial editor language.</param>
    /// <param name="user">The authenticated creator.</param>
    /// <param name="kind">The code or whiteboard workspace kind.</param>
    /// <param name="cancellationToken">Cancels persistence before commit, but never rollback.</param>
    /// <returns>The created room after its usage event has been committed.</returns>
    public Task<RoomState> CreateAsync(RoomName name, RoomLanguage language, AdminUser user,
        RoomKind kind, CancellationToken cancellationToken)
        => _registry.CreateRecordedRoomAsync(name, language, user, kind,
            (room, token) => _statistics.RecordRoomAsync(RoomCreatedEvent.From(room), token), cancellationToken);

    private readonly IRoomRegistry _registry;
    private readonly IUsageEventWriter _statistics;
}

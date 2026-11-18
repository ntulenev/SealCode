using Abstractions;

using Models;

namespace SealCode.Tests;

internal sealed class TestUsageStatisticsRepository : IUsageStatisticsRepository
{
    public bool Enabled => true;

    public List<(AdminUser User, string Provider)> Logins { get; } = [];
    public List<RoomCreatedEvent> Rooms { get; } = [];
    public DateTimeOffset? Cutoff { get; private set; }
    public bool FailWrites { get; set; }
    public UsageStatisticsQuery? LastQuery { get; private set; }

    public Task RecordLoginAsync(AdminUser user, string provider, CancellationToken cancellationToken)
    {
        if (FailWrites)
        {
            throw new InvalidOperationException("Test write failure");
        }
        lock (Logins)
        {
            Logins.Add((user, provider));
        }
        return Task.CompletedTask;
    }

    public Task RecordRoomAsync(RoomCreatedEvent room, CancellationToken cancellationToken)
    {
        if (FailWrites)
        {
            throw new InvalidOperationException("Test write failure");
        }
        lock (Rooms)
        {
            Rooms.Add(room);
        }
        return Task.CompletedTask;
    }

    public Task<UsageReport> ReadAsync(UsageStatisticsQuery query, CancellationToken cancellationToken)
    {
        LastQuery = query;
        return Task.FromResult(new UsageReport(query.From, query.To, query.Offset, query.Limit, Logins.Count, Rooms.Count,
            0, Logins.Count + Rooms.Count, null, null, 0, [], [], []));
    }

    public Task<int> DeleteBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        Cutoff = before;
        return Task.FromResult(0);
    }
}

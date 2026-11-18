namespace Models;

/// <summary>Usage totals and one bounded page for a UTC interval.</summary>
public sealed record UsageReport(DateTimeOffset FromUtc, DateTimeOffset ToUtc, int Offset, int Limit,
    long Logins, long Rooms, long UsersCount, long EventsCount, DateTimeOffset? FirstActivityUtc,
    DateTimeOffset? LastActivityUtc, long BreakdownCount, IReadOnlyList<UsageBreakdown> Breakdown,
    IReadOnlyList<UsageAccountSummary> Users, IReadOnlyList<UsageEventSummary> Events);

namespace Models;

/// <summary>Activity for an individual account.</summary>
public sealed record UsageAccountSummary(string Id, string DisplayName, long Logins, long Rooms,
    DateTimeOffset FirstActivityUtc, DateTimeOffset LastActivityUtc);

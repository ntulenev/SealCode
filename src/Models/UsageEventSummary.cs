namespace Models;

/// <summary>Persisted login or room creation metadata.</summary>
public sealed record UsageEventSummary(long Id, DateTimeOffset OccurredAtUtc, string Type, string? Provider,
    string? RoomId, string? RoomName, string? Kind, string? Language);

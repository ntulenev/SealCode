namespace Models;

/// <summary>Room count for a workspace kind and language.</summary>
public sealed record UsageBreakdown(string Kind, string Language, long Count);

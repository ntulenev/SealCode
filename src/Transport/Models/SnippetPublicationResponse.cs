namespace Transport.Models;

/// <summary>Confirms a committed revision and its application cache status.</summary>
/// <param name="Published">Whether publication completed.</param>
/// <param name="Version">The database version committed by this operation.</param>
/// <param name="CacheUpdated">Whether the published catalog is available in the cache.</param>
public sealed record SnippetPublicationResponse(bool Published, DateTimeOffset? Version, bool CacheUpdated);

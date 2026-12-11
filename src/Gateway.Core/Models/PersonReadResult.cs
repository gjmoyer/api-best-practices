namespace Gateway.Core.Models;

public sealed record CachedPersonData(
    PersonSummary Summary,
    IReadOnlyList<Exposure> Exposures,
    DateTimeOffset FetchedAt);

public sealed record PersonReadResult(
    PersonSummary Summary,
    IReadOnlyList<Exposure> Exposures,
    bool IsStale,
    int StaleAgeSeconds);
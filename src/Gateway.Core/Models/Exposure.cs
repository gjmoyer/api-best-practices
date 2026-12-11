namespace Gateway.Core.Models;

public sealed record Exposure(
    ExposureType Type,
    string Location,
    DateOnly StartDate,
    DateOnly EndDate,
    Confidence Confidence);

public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalItems);
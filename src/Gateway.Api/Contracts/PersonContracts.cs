using Gateway.Core.Models;

namespace Gateway.Api.Contracts;

public sealed record PersonSummaryResponse(
    string PersonId,
    string FullName,
    DateOnly DateOfBirth,
    int ExposureCount,
    DateOnly? LastExposureDate);

public sealed record ExposureResponse(
    ExposureType Type,
    string Location,
    DateOnly StartDate,
    DateOnly EndDate,
    Confidence Confidence);

public sealed record ExposureListResponse(
    string PersonId,
    IReadOnlyList<ExposureResponse> Exposures);

public sealed record ExposureDetailResponse(
    string Location,
    DateOnly StartDate,
    DateOnly EndDate,
    Confidence Confidence);

public sealed record ExposureGroupResponse(
    ExposureType Type,
    IReadOnlyList<ExposureDetailResponse> Exposures);

public sealed record ExposureGroupsResponse(
    string PersonId,
    IReadOnlyList<ExposureGroupResponse> ExposureGroups);

public sealed record SearchResponse(
    IReadOnlyList<PersonSummaryResponse> Items,
    int Page,
    int PageSize,
    int TotalItems);
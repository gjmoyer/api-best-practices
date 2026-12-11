using Gateway.Api.Contracts;
using Gateway.Core.Models;

namespace Gateway.Api.Mapping;

public static class ApiMapper
{
    public static PersonSummaryResponse ToResponse(PersonSummary summary) =>
        new(
            summary.PersonId,
            summary.FullName,
            summary.DateOfBirth,
            summary.ExposureCount,
            summary.LastExposureDate);

    public static ExposureListResponse ToV1Response(string personId, IReadOnlyList<Exposure> exposures) =>
        new(
            personId,
            exposures
                .OrderBy(exposure => exposure.StartDate)
                .ThenBy(exposure => exposure.Type)
                .Select(ToExposureResponse)
                .ToArray());

    public static ExposureGroupsResponse ToV2Response(string personId, IReadOnlyList<Exposure> exposures) =>
        new(
            personId,
            exposures
                .GroupBy(exposure => exposure.Type)
                .OrderBy(group => group.Key)
                .Select(group => new ExposureGroupResponse(
                    group.Key,
                    group
                        .OrderBy(exposure => exposure.StartDate)
                        .Select(exposure => new ExposureDetailResponse(
                            exposure.Location,
                            exposure.StartDate,
                            exposure.EndDate,
                            exposure.Confidence))
                        .ToArray()))
                .ToArray());

    public static SearchResponse ToResponse(PagedResult<PersonSummary> page) =>
        new(
            page.Items.Select(ToResponse).ToArray(),
            page.Page,
            page.PageSize,
            page.TotalItems);

    private static ExposureResponse ToExposureResponse(Exposure exposure) =>
        new(
            exposure.Type,
            exposure.Location,
            exposure.StartDate,
            exposure.EndDate,
            exposure.Confidence);
}
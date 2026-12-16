using System.Text.Json;

namespace Gateway.Core.Upstream;

public sealed class UpstreamRecord
{
    public required string RecordId { get; init; }
    public required string FirstName { get; init; }
    public string? MiddleName { get; init; }
    public required string LastName { get; init; }
    public JsonElement DateOfBirth { get; init; }
    public required List<UpstreamServicePeriod> ServicePeriods { get; init; }
    public int RecordStatus { get; init; }
}

public sealed class UpstreamServicePeriod
{
    public JsonElement StartDate { get; init; }
    public JsonElement EndDate { get; init; }
    public required List<UpstreamExposure> Exposures { get; init; }
}

public sealed class UpstreamExposure
{
    public int TypeCode { get; init; }
    public required string Location { get; init; }
    public JsonElement StartDate { get; init; }
    public JsonElement EndDate { get; init; }
    public int ConfidenceCode { get; init; }
}
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Upstream.Api.Models;

public sealed class SeedDocument
{
    public string SchemaVersion { get; init; } = "1.0";
    public List<UpstreamRecord> Records { get; init; } = [];
}

public sealed class UpstreamRecord
{
    public required string RecordId { get; init; }
    public required string FirstName { get; init; }
    public string? MiddleName { get; init; }
    public required string LastName { get; init; }

    // Intentional union: some records use epoch seconds, others MM/DD/YYYY.
    public JsonElement DateOfBirth { get; init; }

    public List<UpstreamServicePeriod> ServicePeriods { get; init; } = [];
    public int RecordStatus { get; init; }

    [JsonIgnore]
    public string FullName => string.Join(
        ' ',
        new[] { FirstName, MiddleName, LastName }.Where(part => !string.IsNullOrWhiteSpace(part)));
}

public sealed class UpstreamServicePeriod
{
    public JsonElement StartDate { get; init; }
    public JsonElement EndDate { get; init; }
    public List<UpstreamExposure> Exposures { get; init; } = [];
}

public sealed class UpstreamExposure
{
    public int TypeCode { get; init; }
    public required string Location { get; init; }
    public JsonElement StartDate { get; init; }
    public JsonElement EndDate { get; init; }
    public int ConfidenceCode { get; init; }
}
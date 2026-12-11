namespace Gateway.Core.Models;

public sealed record PersonSummary(
    string PersonId,
    string FullName,
    DateOnly DateOfBirth,
    int ExposureCount,
    DateOnly? LastExposureDate);

// Deliberately a closed enum, not an open string: the gateway owns a small,
// versioned exposure vocabulary. Clients get a stable OpenAPI contract and
// v2 grouping stays type-safe. Adding a type is a contract change (new enum
// value + gateway deploy), not a silent upstream passthrough.
public enum ExposureType
{
    BurnPit = 1,
    AgentOrange = 2,
    Asbestos = 3,
    Radiation = 4,
    Chemical = 5
}

public enum Confidence
{
    Confirmed = 1,
    Probable = 2,
    Possible = 3
}
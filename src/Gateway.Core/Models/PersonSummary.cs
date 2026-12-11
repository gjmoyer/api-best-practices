namespace Gateway.Core.Models;

public sealed record PersonSummary(
    string PersonId,
    string FullName,
    DateOnly DateOfBirth,
    int ExposureCount,
    DateOnly? LastExposureDate);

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
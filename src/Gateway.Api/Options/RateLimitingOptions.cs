namespace Gateway.Api.Options;

public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    public int PermitLimitPerMinute { get; init; } = 60;
}
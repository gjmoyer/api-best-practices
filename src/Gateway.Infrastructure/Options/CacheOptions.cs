namespace Gateway.Infrastructure.Options;

public sealed class CacheOptions
{
    public const string SectionName = "Cache";

    public int FreshSeconds { get; init; } = 60;
}
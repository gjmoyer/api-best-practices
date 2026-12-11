namespace Gateway.Infrastructure.Options;

public sealed class StoreOptions
{
    public const string SectionName = "Store";

    public string Provider { get; init; } = "Sqlite";
    public string ConnectionString { get; init; } = string.Empty;
    public string SeedPath { get; init; } = string.Empty;
    public Dictionary<string, int> EntitlementCounts { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}
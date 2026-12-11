using System.Text.Json;

using Upstream.Api.Models;

namespace Upstream.Api.Services;

public sealed class RecordStore
{
    private readonly UpstreamRecord[] _records;

    public RecordStore(IConfiguration configuration, ILogger<RecordStore> logger)
    {
        var path = configuration["Seed:Path"]
            ?? throw new InvalidOperationException("Seed:Path is required.");

        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Seed data not found at '{path}'. Generate it with node scripts/generate-seed.mjs.",
                path);
        }

        var json = File.ReadAllText(path);
        var seed = JsonSerializer.Deserialize<SeedDocument>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException($"Could not deserialize seed data at '{path}'.");

        _records = seed.Records.OrderBy(record => record.RecordId, StringComparer.Ordinal).ToArray();
        logger.LogInformation("Loaded {RecordCount} synthetic upstream records from {SeedPath}", _records.Length, path);
    }

    public UpstreamRecord? Find(string recordId) =>
        _records.FirstOrDefault(record =>
            string.Equals(record.RecordId, recordId, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<UpstreamRecord> Search(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return _records;
        }

        return _records
            .Where(record => record.FullName.Contains(name.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }
}
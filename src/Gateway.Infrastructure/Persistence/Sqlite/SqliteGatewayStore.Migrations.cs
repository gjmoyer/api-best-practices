using System.Globalization;
using System.Reflection;
using System.Text.Json;

using Dapper;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Gateway.Infrastructure.Persistence.Sqlite;

public partial class SqliteGatewayStore
{
    private async Task MigrateAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(
            """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER NOT NULL PRIMARY KEY,
                applied_at TEXT NOT NULL
            );
            """);

        var assembly = Assembly.GetExecutingAssembly();
        var migrationNames = assembly.GetManifestResourceNames()
            .Where(name => name.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        foreach (var resourceName in migrationNames)
        {
            var fileName = resourceName.Split('.').Reverse().Skip(1).FirstOrDefault() ?? resourceName;
            var versionText = fileName.Split('_')[0];
            if (!int.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            {
                throw new InvalidOperationException($"Migration resource '{resourceName}' does not start with a numeric version.");
            }

            var applied = await connection.ExecuteScalarAsync<long>(
                "SELECT COUNT(1) FROM schema_migrations WHERE version = @version",
                new { version });

            if (applied > 0)
            {
                continue;
            }

            await using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Migration resource '{resourceName}' was not found.");
            using var reader = new StreamReader(stream);
            var sql = await reader.ReadToEndAsync(cancellationToken);

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await connection.ExecuteAsync(sql, transaction: transaction);
            await connection.ExecuteAsync(
                "INSERT INTO schema_migrations (version, applied_at) VALUES (@version, @appliedAt)",
                new { version, appliedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) },
                transaction);
            await transaction.CommitAsync(cancellationToken);

            _logger.LogInformation("Applied SQLite migration {Version} ({ResourceName}).", version, resourceName);
        }
    }

    private async Task SeedAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var existing = await connection.ExecuteScalarAsync<long>("SELECT COUNT(1) FROM person_id_map");
        if (existing > 0)
        {
            return;
        }

        if (!File.Exists(_seedPath))
        {
            throw new FileNotFoundException(
                $"Seed file not found at '{_seedPath}'. Generate it with node scripts/generate-seed.mjs.",
                _seedPath);
        }

        await using var stream = File.OpenRead(_seedPath);
        var seed = await JsonSerializer.DeserializeAsync<SeedFile>(
            stream,
            new JsonSerializerOptions(JsonSerializerDefaults.Web),
            cancellationToken)
            ?? throw new InvalidOperationException($"Could not deserialize seed file '{_seedPath}'.");

        var records = seed.Records
            .OrderBy(record => record.RecordId, StringComparer.Ordinal)
            .ToArray();

        if (records.Length == 0)
        {
            throw new InvalidOperationException($"Seed file '{_seedPath}' contains no records.");
        }

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        for (var index = 0; index < records.Length; index++)
        {
            var consumerPersonId = $"PER-{index + 1:D6}";
            await connection.ExecuteAsync(
                "INSERT INTO person_id_map (consumer_person_id, upstream_person_id) VALUES (@consumerPersonId, @upstreamPersonId)",
                new { consumerPersonId, upstreamPersonId = records[index].RecordId },
                transaction);
        }

        foreach (var (clientId, count) in _entitlementCounts)
        {
            if (count < 0)
            {
                throw new InvalidOperationException($"Entitlement count for '{clientId}' cannot be negative.");
            }

            var take = Math.Min(count, records.Length);
            for (var index = 0; index < take; index++)
            {
                await connection.ExecuteAsync(
                    "INSERT INTO client_entitlements (client_id, consumer_person_id) VALUES (@clientId, @consumerPersonId)",
                    new { clientId, consumerPersonId = $"PER-{index + 1:D6}" },
                    transaction);
            }
        }

        await transaction.CommitAsync(cancellationToken);

        _logger.LogInformation(
            "Seeded {PersonCount} person mappings and {ClientCount} entitlement sets.",
            records.Length,
            _entitlementCounts.Count);
    }

    private sealed class SeedFile
    {
        public List<SeedRecord> Records { get; init; } = [];
    }

    private sealed class SeedRecord
    {
        public required string RecordId { get; init; }
    }
}
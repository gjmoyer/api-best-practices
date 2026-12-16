using System.Globalization;
using System.Text.Json;

using Dapper;

using Gateway.Core.Audit;
using Gateway.Core.Ports;
using Gateway.Infrastructure.Options;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Gateway.Infrastructure.Persistence.Sqlite;

/// <summary>
/// SQLite store for the gateway. One class across partial files, split by port:
/// directory and entitlements here, migrations and seeding, audit writes, and
/// corrections in sibling files. The single class is intentional: the correction
/// path commits correction, audit, outbox, and idempotency rows on one connection
/// in one BEGIN IMMEDIATE transaction. The port interfaces in
/// <c>Gateway.Core</c> remain the provider boundary.
/// </summary>
public sealed partial class SqliteGatewayStore : IPersonDirectory, IEntitlementStore, IStoreInitializer, IStoreHealthCheck, IAuditWriter, ICorrectionWriter, ICorrectionReader, IOutboxStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _connectionString;
    private readonly string _seedPath;
    private readonly IReadOnlyDictionary<string, int> _entitlementCounts;
    private readonly ILogger<SqliteGatewayStore> _logger;
    private readonly TimeProvider _timeProvider;

    public SqliteGatewayStore(
        IOptions<StoreOptions> options,
        TimeProvider timeProvider,
        ILogger<SqliteGatewayStore> logger)
    {
        var value = options.Value;
        _connectionString = value.ConnectionString;
        _seedPath = value.SeedPath;
        _entitlementCounts = value.EntitlementCounts;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        EnsureDataDirectory();

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync("PRAGMA journal_mode=WAL;");
        await MigrateAsync(connection, cancellationToken);
        await SeedAsync(connection, cancellationToken);
    }

    public async Task<string?> GetUpstreamIdAsync(string consumerPersonId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<string?>(
            "SELECT upstream_person_id FROM person_id_map WHERE consumer_person_id = @consumerPersonId",
            new { consumerPersonId });
    }

    public async Task<string?> GetConsumerIdAsync(string upstreamPersonId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<string?>(
            "SELECT consumer_person_id FROM person_id_map WHERE upstream_person_id = @upstreamPersonId",
            new { upstreamPersonId });
    }

    public async Task<IReadOnlyDictionary<string, string>> GetConsumerIdsAsync(
        IReadOnlyCollection<string> upstreamPersonIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var ids = upstreamPersonIds.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            return result;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken);
        foreach (var batch in ids.Chunk(500))
        {
            var rows = await connection.QueryAsync<PersonIdPair>(
                """
                SELECT upstream_person_id AS UpstreamPersonId, consumer_person_id AS ConsumerPersonId
                FROM person_id_map
                WHERE upstream_person_id IN @Ids
                """,
                new { Ids = batch });

            foreach (var row in rows)
            {
                result[row.UpstreamPersonId] = row.ConsumerPersonId;
            }
        }

        return result;
    }

    public async Task<bool> IsEntitledAsync(string clientId, string consumerPersonId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var count = await connection.ExecuteScalarAsync<long>(
            """
            SELECT COUNT(1)
            FROM client_entitlements
            WHERE client_id = @clientId AND consumer_person_id = @consumerPersonId
            """,
            new { clientId, consumerPersonId });

        return count > 0;
    }

    public async Task<bool> HasAnyEntitlementAsync(string clientId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var count = await connection.ExecuteScalarAsync<long>(
            "SELECT COUNT(1) FROM client_entitlements WHERE client_id = @clientId",
            new { clientId });

        return count > 0;
    }

    public async Task<IReadOnlySet<string>> GetEntitledConsumerIdsAsync(
        string clientId,
        IReadOnlyCollection<string> consumerPersonIds,
        CancellationToken cancellationToken)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var ids = consumerPersonIds.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            return result;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken);
        foreach (var batch in ids.Chunk(500))
        {
            var rows = await connection.QueryAsync<string>(
                """
                SELECT consumer_person_id
                FROM client_entitlements
                WHERE client_id = @clientId AND consumer_person_id IN @Ids
                """,
                new { clientId, Ids = batch });

            foreach (var row in rows)
            {
                result.Add(row);
            }
        }

        return result;
    }

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);

            // Exercise both writes without leaving probe events for the relay.
            // Bound contention with real requests on SQLite's single writer.
            connection.DefaultTimeout = 1;
            await connection.ExecuteAsync("PRAGMA busy_timeout=1000;");
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            var probe = new AuditEntry("readiness", null, "/health/ready", "GET", "probe", 200, Guid.NewGuid().ToString("N"));
            await InsertAuditAndOutboxAsync(connection, transaction, probe, Timestamp());
            await transaction.RollbackAsync(cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(exception, "SQLite health probe failed.");
            return false;
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await connection.ExecuteAsync("PRAGMA foreign_keys=ON;");
        await connection.ExecuteAsync("PRAGMA busy_timeout=5000;");
        return connection;
    }

    private void EnsureDataDirectory()
    {
        var dataSource = new SqliteConnectionStringBuilder(_connectionString).DataSource;
        if (string.IsNullOrWhiteSpace(dataSource) || dataSource == ":memory:")
        {
            return;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(dataSource));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private string Timestamp() => _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);

    private sealed class PersonIdPair
    {
        public required string UpstreamPersonId { get; set; }
        public required string ConsumerPersonId { get; set; }
    }
}
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

using Dapper;

using Gateway.Core.Audit;
using Gateway.Core.Corrections;
using Gateway.Core.Ports;
using Gateway.Infrastructure.Options;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Gateway.Infrastructure.Persistence.Sqlite;

/// <summary>
/// SQLite store for the gateway. The single class is intentional: the correction path
/// commits correction, audit, outbox, and idempotency rows on one connection in one
/// BEGIN IMMEDIATE transaction, and the read paths share the same connection setup.
/// Splitting the interfaces across classes would duplicate that plumbing and risk partial
/// commits. The port interfaces in <c>Gateway.Core</c> remain the provider boundary.
/// </summary>
public sealed class SqliteGatewayStore : IPersonDirectory, IEntitlementStore, IStoreInitializer, IStoreHealthCheck, IAuditWriter, ICorrectionWriter, ICorrectionReader, IOutboxStore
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

    public async Task<IReadOnlySet<string>> GetEntitledPersonIdsAsync(string clientId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var ids = await connection.QueryAsync<string>(
            "SELECT consumer_person_id FROM client_entitlements WHERE client_id = @clientId",
            new { clientId });

        return new HashSet<string>(ids, StringComparer.Ordinal);
    }

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            return await connection.ExecuteScalarAsync<long>("SELECT 1") == 1;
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

    public async Task WriteAsync(IReadOnlyList<AuditEntry> entries, CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return;
        }

        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            var now = Timestamp();

            foreach (var entry in entries)
            {
                await InsertAuditAsync(connection, transaction, entry, now);
                await InsertOutboxAsync(
                    connection,
                    transaction,
                    "audit",
                    JsonSerializer.Serialize(entry, JsonOptions),
                    entry.CorrelationId,
                    now);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Audit write failed; the request must not proceed.");
            throw new AuditUnavailableException("The audit store is unavailable.", exception);
        }
    }

    public async Task<CorrectionCreationResult> CreateAsync(
        CorrectionSubmission submission,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);

            // BEGIN IMMEDIATE serializes writers inside SQLite. The composite idempotency
            // key plus a unique constraint is the real concurrency guard; it is a database
            // constraint, not a process-local lock, so it survives a future Azure SQL provider.
            await using var transaction = connection.BeginTransaction(IsolationLevel.Serializable, deferred: false);
            var now = _timeProvider.GetUtcNow();
            var nowText = now.ToString("O", CultureInfo.InvariantCulture);
            var expiresAt = now.AddHours(24).ToString("O", CultureInfo.InvariantCulture);

            var existing = await connection.QuerySingleOrDefaultAsync<IdempotencyRow>(
                """
                SELECT request_hash AS RequestHash, status_code AS StatusCode, response_body AS ResponseBody, expires_at AS ExpiresAt
                FROM idempotency_keys
                WHERE client_id = @ClientId AND endpoint = @Endpoint AND consumer_person_id = @ConsumerPersonId AND key = @Key
                """,
                new
                {
                    submission.ClientId,
                    submission.Endpoint,
                    submission.ConsumerPersonId,
                    Key = submission.IdempotencyKey
                },
                transaction);

            if (existing is not null)
            {
                var expired = DateTimeOffset.TryParse(existing.ExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var expiry) && expiry <= now;
                if (!expired)
                {
                    if (!string.Equals(existing.RequestHash, submission.RequestHash, StringComparison.Ordinal))
                    {
                        throw new IdempotencyConflictException();
                    }

                    if (string.IsNullOrWhiteSpace(existing.ResponseBody))
                    {
                        throw new IdempotencyInProgressException();
                    }

                    await InsertAuditAsync(
                        connection,
                        transaction,
                        CreateAuditEntry(submission, "replayed", 201),
                        nowText);
                    await InsertOutboxAsync(
                        connection,
                        transaction,
                        "audit",
                        JsonSerializer.Serialize(CreateAuditEntry(submission, "replayed", 201), JsonOptions),
                        submission.CorrelationId,
                        nowText);
                    await transaction.CommitAsync(cancellationToken);

                    var replayId = JsonSerializer.Deserialize<CorrectionResponse>(existing.ResponseBody, JsonOptions)?.RequestId
                        ?? throw new InvalidOperationException("Stored idempotent response is invalid.");
                    return new CorrectionCreationResult(true, replayId, existing.ResponseBody);
                }

                await connection.ExecuteAsync(
                    "DELETE FROM idempotency_keys WHERE client_id = @ClientId AND endpoint = @Endpoint AND consumer_person_id = @ConsumerPersonId AND key = @Key",
                    new { submission.ClientId, submission.Endpoint, submission.ConsumerPersonId, Key = submission.IdempotencyKey },
                    transaction);
            }

            var requestId = Guid.NewGuid().ToString("N");
            var responseJson = JsonSerializer.Serialize(
                new CorrectionResponse(requestId, submission.ConsumerPersonId, "submitted", now),
                JsonOptions);
            var auditEntry = CreateAuditEntry(submission, "created", 201);

            await connection.ExecuteAsync(
                """
                INSERT INTO correction_requests
                    (id, consumer_person_id, client_id, reason, correlation_id, created_at, status)
                VALUES
                    (@Id, @ConsumerPersonId, @ClientId, @Reason, @CorrelationId, @CreatedAt, 'submitted')
                """,
                new
                {
                    Id = requestId,
                    submission.ConsumerPersonId,
                    submission.ClientId,
                    submission.Reason,
                    submission.CorrelationId,
                    CreatedAt = nowText
                },
                transaction);

            await InsertAuditAsync(connection, transaction, auditEntry, nowText);
            await InsertOutboxAsync(
                connection,
                transaction,
                "audit",
                JsonSerializer.Serialize(auditEntry, JsonOptions),
                submission.CorrelationId,
                nowText);
            await InsertOutboxAsync(
                connection,
                transaction,
                "correction_requested",
                JsonSerializer.Serialize(new CorrectionOutboxPayload(requestId, submission.ConsumerPersonId, submission.ClientId), JsonOptions),
                submission.CorrelationId,
                nowText);

            await connection.ExecuteAsync(
                """
                INSERT INTO idempotency_keys
                    (client_id, endpoint, consumer_person_id, key, request_hash, status_code, response_body, created_at, expires_at)
                VALUES
                    (@ClientId, @Endpoint, @ConsumerPersonId, @Key, @RequestHash, @StatusCode, @ResponseBody, @CreatedAt, @ExpiresAt)
                """,
                new
                {
                    submission.ClientId,
                    submission.Endpoint,
                    submission.ConsumerPersonId,
                    Key = submission.IdempotencyKey,
                    submission.RequestHash,
                    StatusCode = 201,
                    ResponseBody = responseJson,
                    CreatedAt = nowText,
                    ExpiresAt = expiresAt
                },
                transaction);

            await transaction.CommitAsync(cancellationToken);
            return new CorrectionCreationResult(false, requestId, responseJson);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not IdempotencyConflictException and not IdempotencyInProgressException)
        {
            _logger.LogError(exception, "Correction request transaction failed.");
            throw new AuditUnavailableException("The correction request could not be persisted.", exception);
        }
    }

    public async Task<CorrectionRecord?> GetAsync(
        string requestId,
        string clientId,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<CorrectionRow>(
            """
            SELECT id AS RequestId, consumer_person_id AS ConsumerPersonId, client_id AS ClientId,
                   status AS Status, created_at AS CreatedAt
            FROM correction_requests
            WHERE id = @RequestId AND client_id = @ClientId
            """,
            new { RequestId = requestId, ClientId = clientId });

        if (row is null)
        {
            return null;
        }

        return new CorrectionRecord(
            row.RequestId,
            row.ConsumerPersonId,
            row.ClientId,
            row.Status,
            DateTimeOffset.Parse(row.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }

    public async Task<IReadOnlyList<OutboxMessage>> GetPendingOutboxAsync(
        int batchSize,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var now = Timestamp();
        var rows = await connection.QueryAsync<OutboxMessage>(
            """
            SELECT id AS Id, event_type AS EventType, payload AS Payload, correlation_id AS CorrelationId, attempts AS Attempts
            FROM outbox_messages
            WHERE sent_at IS NULL
              AND (next_attempt_at IS NULL OR next_attempt_at <= @Now)
            ORDER BY created_at
            LIMIT @BatchSize
            """,
            new { Now = now, BatchSize = batchSize });

        return rows.ToArray();
    }

    public async Task MarkOutboxSentAsync(string id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(
            "UPDATE outbox_messages SET sent_at = @SentAt, last_error = NULL, next_attempt_at = NULL WHERE id = @Id",
            new { Id = id, SentAt = Timestamp() });
    }

    public async Task MarkOutboxFailedAsync(
        string id,
        string error,
        int attempts,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var delaySeconds = Math.Min(300, Math.Pow(2, Math.Max(1, attempts + 1)));
        await connection.ExecuteAsync(
            """
            UPDATE outbox_messages
            SET attempts = attempts + 1,
                last_error = @Error,
                next_attempt_at = @NextAttemptAt
            WHERE id = @Id
            """,
            new
            {
                Id = id,
                Error = error,
                NextAttemptAt = _timeProvider.GetUtcNow().AddSeconds(delaySeconds).ToString("O", CultureInfo.InvariantCulture)
            });
    }

    private static AuditEntry CreateAuditEntry(CorrectionSubmission submission, string outcome, int statusCode) =>
        new(
            submission.ClientId,
            submission.ConsumerPersonId,
            submission.Endpoint,
            "POST",
            outcome,
            statusCode,
            submission.CorrelationId);

    private static async Task InsertAuditAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction transaction,
        AuditEntry entry,
        string now)
    {
        await connection.ExecuteAsync(
            """
            INSERT INTO audit_log
                (id, occurred_at, client_id, person_id, endpoint, method, outcome, status_code, correlation_id, stale_age_seconds, created_at)
            VALUES
                (@Id, @OccurredAt, @ClientId, @PersonId, @Endpoint, @Method, @Outcome, @StatusCode, @CorrelationId, @StaleAgeSeconds, @OccurredAt)
            """,
            new
            {
                Id = Guid.NewGuid().ToString("N"),
                OccurredAt = now,
                entry.ClientId,
                entry.PersonId,
                entry.Endpoint,
                entry.Method,
                entry.Outcome,
                entry.StatusCode,
                entry.CorrelationId,
                entry.StaleAgeSeconds
            },
            transaction);
    }

    private static async Task InsertOutboxAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction transaction,
        string eventType,
        string payload,
        string correlationId,
        string now)
    {
        await connection.ExecuteAsync(
            """
            INSERT INTO outbox_messages (id, event_type, payload, correlation_id, created_at)
            VALUES (@Id, @EventType, @Payload, @CorrelationId, @CreatedAt)
            """,
            new
            {
                Id = Guid.NewGuid().ToString("N"),
                EventType = eventType,
                Payload = payload,
                CorrelationId = correlationId,
                CreatedAt = now
            },
            transaction);
    }

    private string Timestamp() => _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);

    private sealed class IdempotencyRow
    {
        public required string RequestHash { get; set; }
        public int StatusCode { get; set; }
        public string? ResponseBody { get; set; }
        public required string ExpiresAt { get; set; }
    }

    private sealed record CorrectionResponse(
        string RequestId,
        string PersonId,
        string Status,
        DateTimeOffset CreatedAt);

    private sealed record CorrectionOutboxPayload(string CorrectionRequestId, string PersonId, string ClientId);

    private sealed class CorrectionRow
    {
        public required string RequestId { get; set; }
        public required string ConsumerPersonId { get; set; }
        public required string ClientId { get; set; }
        public required string Status { get; set; }
        public required string CreatedAt { get; set; }
    }

    private sealed class PersonIdPair
    {
        public required string UpstreamPersonId { get; set; }
        public required string ConsumerPersonId { get; set; }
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
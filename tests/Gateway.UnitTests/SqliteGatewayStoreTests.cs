using Gateway.Core.Audit;
using Gateway.Core.Corrections;
using Gateway.Infrastructure.Options;
using Gateway.Infrastructure.Persistence.Sqlite;

using Microsoft.Data.Sqlite;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Gateway.UnitTests;

[TestClass]
public sealed class SqliteGatewayStoreTests
{
    private string _databasePath = string.Empty;

    [TestInitialize]
    public void Initialize()
    {
        _databasePath = Path.Combine(Path.GetTempPath(), $"gateway-test-{Guid.NewGuid():N}.db");
    }

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            var path = _databasePath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [TestMethod]
    public async Task Initialize_SeedsPersonMapAndEntitlements_Idempotently()
    {
        var store = CreateStore();
        await store.InitializeAsync(CancellationToken.None);
        await store.InitializeAsync(CancellationToken.None);

        Assert.AreEqual("A-100001", await store.GetUpstreamIdAsync("PER-000001", CancellationToken.None));
        Assert.AreEqual("PER-000001", await store.GetConsumerIdAsync("A-100001", CancellationToken.None));
        Assert.IsNull(await store.GetUpstreamIdAsync("PER-999999", CancellationToken.None));

        Assert.IsTrue(await store.IsEntitledAsync("records-reader", "PER-000150", CancellationToken.None));
        Assert.IsFalse(await store.IsEntitledAsync("records-reader", "PER-000151", CancellationToken.None));
        Assert.IsTrue(await store.IsEntitledAsync("records-reader-limited", "PER-000050", CancellationToken.None));
        Assert.IsFalse(await store.IsEntitledAsync("records-reader-limited", "PER-000051", CancellationToken.None));
        Assert.IsTrue(await store.IsHealthyAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task Readiness_ProbesBothWrites_WithoutLeavingRows()
    {
        var store = CreateStore();
        await store.InitializeAsync(CancellationToken.None);
        Assert.IsTrue(await store.IsHealthyAsync(CancellationToken.None));
        Assert.AreEqual(0, (await store.GetPendingOutboxAsync(10, CancellationToken.None)).Count);

        await using var connection = new SqliteConnection($"Data Source={_databasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TRIGGER fail_outbox BEFORE INSERT ON outbox_messages
            BEGIN
                SELECT RAISE(ABORT, 'outbox writes disabled');
            END;
            """;
        await command.ExecuteNonQueryAsync();
        Assert.IsFalse(await store.IsHealthyAsync(CancellationToken.None));
        command.CommandText = "SELECT COUNT(*) FROM audit_log";
        Assert.AreEqual(0L, await command.ExecuteScalarAsync());
    }

    [TestMethod]
    public async Task Migration_ReplaysMostRecentLegacyPath_AndKeepsVersionsSeparate()
    {
        var store = CreateStore();
        await store.InitializeAsync(CancellationToken.None);
        await using var connection = new SqliteConnection($"Data Source={_databasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM schema_migrations WHERE version = 3;
            INSERT INTO idempotency_keys
                (client_id, endpoint, consumer_person_id, key, request_hash, status_code, response_body, created_at, expires_at)
            VALUES
                ('client', '/v1/persons/PER-000001/correction-requests', 'PER-000001', 'key', 'hash', 201, '{"requestId":"older"}', '2099-01-01', '2099-01-02'),
                ('client', '/V1/Persons/PER-000001/correction-requests/', 'PER-000001', 'key', 'hash', 201, '{"requestId":"latest"}', '2099-01-02', '2099-01-03'),
                ('client', '/v2/persons/PER-000001/correction-requests', 'PER-000001', 'key', 'hash', 201, '{"requestId":"v2"}', '2099-01-01', '2099-01-02');
            """;
        await command.ExecuteNonQueryAsync();

        await store.InitializeAsync(CancellationToken.None);
        var submission = new CorrectionSubmission("client", "PER-000001", "Correction reason", "key", "hash",
            "correlation", "CreateCorrectionV1", "/v1/persons/PER-000001/correction-requests");
        var v1 = await store.CreateAsync(submission, CancellationToken.None);
        var v2 = await store.CreateAsync(submission with { OperationName = "CreateCorrectionV2" }, CancellationToken.None);
        Assert.IsTrue(v1.Replayed);
        Assert.AreEqual("latest", v1.RequestId);
        Assert.IsTrue(v2.Replayed);
        Assert.AreEqual("v2", v2.RequestId);
    }

    [TestMethod]
    public async Task WriteAudit_CreatesPendingOutbox_AndMarkSentRemovesIt()
    {
        var store = CreateStore();
        await store.InitializeAsync(CancellationToken.None);

        var entry = new AuditEntry(
            "records-reader",
            "PER-000001",
            "/v1/persons/PER-000001",
            "GET",
            "success",
            200,
            "corr-outbox-test");
        await ((Gateway.Core.Ports.IAuditWriter)store).WriteAsync([entry], CancellationToken.None);

        var pending = await store.GetPendingOutboxAsync(10, CancellationToken.None);

        Assert.AreEqual(1, pending.Count);
        Assert.AreEqual("audit", pending[0].EventType);
        Assert.AreEqual(0L, pending[0].Attempts);

        await store.MarkOutboxSentAsync(pending[0].Id, CancellationToken.None);

        Assert.AreEqual(0, (await store.GetPendingOutboxAsync(10, CancellationToken.None)).Count);
    }

    [TestMethod]
    public async Task MarkOutboxFailed_RecordsAttemptAndBacksOffPendingMessage()
    {
        var store = CreateStore();
        await store.InitializeAsync(CancellationToken.None);
        await ((Gateway.Core.Ports.IAuditWriter)store).WriteAsync(
            [new AuditEntry("records-reader", "PER-000001", "/v1/persons/PER-000001", "GET", "success", 200, "corr-failed-test")],
            CancellationToken.None);
        var pending = await store.GetPendingOutboxAsync(10, CancellationToken.None);
        Assert.AreEqual(1, pending.Count);

        await store.MarkOutboxFailedAsync(pending[0].Id, "simulated delivery failure", 0, CancellationToken.None);

        // Backoff: the message is no longer pending until next_attempt_at passes.
        Assert.AreEqual(0, (await store.GetPendingOutboxAsync(10, CancellationToken.None)).Count);

        await using var connection = new SqliteConnection($"Data Source={_databasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT attempts, last_error, sent_at, next_attempt_at FROM outbox_messages WHERE id = $id";
        command.Parameters.AddWithValue("$id", pending[0].Id);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        Assert.AreEqual(1L, reader.GetInt64(0));
        Assert.AreEqual("simulated delivery failure", reader.GetString(1));
        Assert.IsTrue(reader.IsDBNull(2));
        Assert.IsFalse(reader.IsDBNull(3));
    }

    private SqliteGatewayStore CreateStore()
    {
        var options = Options.Create(new StoreOptions
        {
            Provider = "Sqlite",
            ConnectionString = $"Data Source={_databasePath}",
            SeedPath = Path.Combine(AppContext.BaseDirectory, "seed", "upstream-persons.json"),
            EntitlementCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["records-reader"] = 150,
                ["records-reader-limited"] = 50
            }
        });

        return new SqliteGatewayStore(options, TimeProvider.System, NullLogger<SqliteGatewayStore>.Instance);
    }
}
using Gateway.Core.Audit;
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
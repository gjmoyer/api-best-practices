using Gateway.Infrastructure.Options;
using Gateway.Infrastructure.Persistence.Sqlite;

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
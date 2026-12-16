using System.Text.Json;

using Gateway.Core.Models;
using Gateway.Core.Ports;
using Gateway.Core.Services;
using Gateway.Core.Upstream;

using Microsoft.Extensions.Time.Testing;

namespace Gateway.UnitTests;

[TestClass]
public sealed class PersonQueryServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public async Task GetPersonAsync_WhenNotEntitled_ReturnsNullWithoutCacheOrUpstream()
    {
        var directory = new FakePersonDirectory();
        directory.UpstreamByConsumer["PER-000001"] = "A-100001";
        var entitlements = new FakeEntitlementStore();
        var upstream = new FakeUpstreamRecordSource();
        var cache = new FakePersonCache();
        var service = CreateService(directory, entitlements, upstream, cache);

        var result = await service.GetPersonAsync("records-reader", "PER-000001", CancellationToken.None);

        Assert.IsNull(result);
        Assert.AreEqual(1, entitlements.IsEntitledCalls);
        Assert.AreEqual(0, cache.GetCalls);
        Assert.AreEqual(0, upstream.GetRecordCalls);
    }

    [TestMethod]
    public async Task GetPersonAsync_WhenCacheIsFresh_ReturnsCachedDataWithoutUpstream()
    {
        var cached = Cached("PER-000001", Now.AddSeconds(-10));
        var directory = new FakePersonDirectory();
        var entitlements = new FakeEntitlementStore();
        entitlements.Entitled.Add("PER-000001");
        var upstream = new FakeUpstreamRecordSource();
        var cache = new FakePersonCache();
        cache.Entries["PER-000001"] = cached;
        var service = CreateService(directory, entitlements, upstream, cache);

        var result = await service.GetPersonAsync("records-reader", "PER-000001", CancellationToken.None);

        Assert.IsNotNull(result);
        Assert.IsFalse(result.IsStale);
        Assert.AreEqual(0, result.StaleAgeSeconds);
        Assert.AreSame(cached.Summary, result.Summary);
        Assert.AreEqual(0, upstream.GetRecordCalls);
        Assert.AreEqual(0, cache.SetCalls);
    }

    [TestMethod]
    public async Task GetPersonAsync_OnCacheMiss_FetchesMapsAndCaches()
    {
        var directory = new FakePersonDirectory();
        directory.UpstreamByConsumer["PER-000001"] = "A-100001";
        var entitlements = new FakeEntitlementStore();
        entitlements.Entitled.Add("PER-000001");
        var upstream = new FakeUpstreamRecordSource
        {
            GetRecord = id => id == "A-100001"
                ? CreateRecord("A-100001", "Avery", "Castillo", Exposure())
                : null
        };
        var cache = new FakePersonCache();
        var service = CreateService(directory, entitlements, upstream, cache);

        var result = await service.GetPersonAsync("records-reader", "PER-000001", CancellationToken.None);

        Assert.IsNotNull(result);
        Assert.IsFalse(result.IsStale);
        Assert.AreEqual("PER-000001", result.Summary.PersonId);
        Assert.AreEqual("Avery Castillo", result.Summary.FullName);
        Assert.AreEqual(1, result.Summary.ExposureCount);
        Assert.AreEqual(1, result.Exposures.Count);
        Assert.AreEqual(1, cache.SetCalls);
        Assert.AreEqual(1, cache.Entries.Count);
        Assert.AreEqual(Now, cache.Entries["PER-000001"].FetchedAt);
    }

    [TestMethod]
    public async Task GetPersonAsync_WhenUpstreamRecordIsMissing_ReturnsNullWithoutCaching()
    {
        var directory = new FakePersonDirectory();
        directory.UpstreamByConsumer["PER-000001"] = "A-100001";
        var entitlements = new FakeEntitlementStore();
        entitlements.Entitled.Add("PER-000001");
        var upstream = new FakeUpstreamRecordSource { GetRecord = _ => null };
        var cache = new FakePersonCache();
        var service = CreateService(directory, entitlements, upstream, cache);

        var result = await service.GetPersonAsync("records-reader", "PER-000001", CancellationToken.None);

        Assert.IsNull(result);
        Assert.AreEqual(0, cache.SetCalls);
    }

    [TestMethod]
    public async Task GetPersonAsync_AtFreshnessBoundary_RemovesMissingRecord()
    {
        const string id = "PER-000001";
        var clock = new FakeTimeProvider(Now);
        var cache = new FakePersonCache();
        cache.Entries[id] = Cached(id, Now);
        var directory = new FakePersonDirectory();
        directory.UpstreamByConsumer[id] = "A-100001";
        var entitlements = new FakeEntitlementStore();
        entitlements.Entitled.Add(id);
        var upstream = new FakeUpstreamRecordSource();
        var service = new PersonQueryService(directory, entitlements, upstream, cache, clock);

        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.IsNotNull(await service.GetPersonAsync("reader", id, CancellationToken.None));
        Assert.AreEqual(0, upstream.GetRecordCalls);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.IsNull(await service.GetPersonAsync("reader", id, CancellationToken.None));
        Assert.AreEqual(1, upstream.GetRecordCalls);
        Assert.AreEqual(0, cache.Entries.Count);
    }

    [TestMethod]
    public async Task GetPersonAsync_WhenUpstreamFails_ServesStaleCacheWithAge()
    {
        var cached = Cached("PER-000001", Now.AddSeconds(-120));
        var directory = new FakePersonDirectory();
        directory.UpstreamByConsumer["PER-000001"] = "A-100001";
        var entitlements = new FakeEntitlementStore();
        entitlements.Entitled.Add("PER-000001");
        var upstream = new FakeUpstreamRecordSource
        {
            GetRecord = _ => throw new UpstreamUnavailableException("Upstream is down.")
        };
        var cache = new FakePersonCache();
        cache.Entries["PER-000001"] = cached;
        var service = CreateService(directory, entitlements, upstream, cache);

        var result = await service.GetPersonAsync("records-reader", "PER-000001", CancellationToken.None);

        Assert.IsNotNull(result);
        Assert.IsTrue(result.IsStale);
        Assert.AreEqual(120, result.StaleAgeSeconds);
        Assert.AreSame(cached.Summary, result.Summary);
        Assert.AreEqual(0, cache.SetCalls);
    }

    [TestMethod]
    public async Task GetPersonAsync_WhenUpstreamFailsWithColdCache_Throws()
    {
        var directory = new FakePersonDirectory();
        directory.UpstreamByConsumer["PER-000001"] = "A-100001";
        var entitlements = new FakeEntitlementStore();
        entitlements.Entitled.Add("PER-000001");
        var upstream = new FakeUpstreamRecordSource
        {
            GetRecord = _ => throw new UpstreamUnavailableException("Upstream is down.")
        };
        var service = CreateService(directory, entitlements, upstream, new FakePersonCache());

        await Assert.ThrowsExactlyAsync<UpstreamUnavailableException>(
            () => service.GetPersonAsync("records-reader", "PER-000001", CancellationToken.None));
    }

    [TestMethod]
    public async Task GetPersonAsync_WhenUpstreamContractFails_DoesNotServeStaleCache()
    {
        var directory = new FakePersonDirectory();
        directory.UpstreamByConsumer["PER-000001"] = "A-100001";
        var entitlements = new FakeEntitlementStore();
        entitlements.Entitled.Add("PER-000001");
        var upstream = new FakeUpstreamRecordSource
        {
            GetRecord = _ => throw new UpstreamContractException("Schema drift.")
        };
        var cache = new FakePersonCache();
        cache.Entries["PER-000001"] = Cached("PER-000001", Now.AddSeconds(-120));
        var service = CreateService(directory, entitlements, upstream, cache);

        await Assert.ThrowsExactlyAsync<UpstreamContractException>(
            () => service.GetPersonAsync("records-reader", "PER-000001", CancellationToken.None));
    }

    [TestMethod]
    public async Task SearchAsync_FiltersByEntitlementBeforeSortingAndPaging()
    {
        var directory = new FakePersonDirectory();
        directory.UpstreamByConsumer["PER-000001"] = "A-100001";
        directory.UpstreamByConsumer["PER-000002"] = "A-100002";
        directory.UpstreamByConsumer["PER-000003"] = "A-100003";
        var entitlements = new FakeEntitlementStore();
        entitlements.Entitled.Add("PER-000001");
        entitlements.Entitled.Add("PER-000003");
        var upstream = new FakeUpstreamRecordSource
        {
            Search = _ =>
            [
                CreateRecord("A-100001", "Zulu", "Person", Exposure()),
                CreateRecord("A-100002", "Alpha", "Person", Exposure()),
                CreateRecord("A-100003", "Mike", "Person", Exposure())
            ]
        };
        var service = CreateService(directory, entitlements, upstream, new FakePersonCache());

        var firstPage = await service.SearchAsync("records-reader", "Person", 1, 1, CancellationToken.None);
        var secondPage = await service.SearchAsync("records-reader", "Person", 2, 1, CancellationToken.None);

        Assert.AreEqual(2, firstPage.TotalItems);
        Assert.AreEqual(1, firstPage.Items.Count);
        Assert.AreEqual("Mike Person", firstPage.Items[0].FullName);
        Assert.AreEqual(1, secondPage.Items.Count);
        Assert.AreEqual("Zulu Person", secondPage.Items[0].FullName);
        Assert.AreEqual(2, upstream.SearchCalls);
    }

    [TestMethod]
    public async Task SearchAsync_WithHugePage_ReturnsEmptyInsteadOfFirstPage()
    {
        var directory = new FakePersonDirectory();
        directory.UpstreamByConsumer["PER-000001"] = "A-100001";
        var entitlements = new FakeEntitlementStore();
        entitlements.Entitled.Add("PER-000001");
        var upstream = new FakeUpstreamRecordSource
        {
            Search = _ => [CreateRecord("A-100001", "Zulu", "Person", Exposure())]
        };
        var service = CreateService(directory, entitlements, upstream, new FakePersonCache());

        // (int.MaxValue - 1) * 50 overflows int; this must saturate to an empty page.
        var result = await service.SearchAsync(
            "records-reader", "Person", int.MaxValue, 50, CancellationToken.None);

        Assert.AreEqual(1, result.TotalItems);
        Assert.AreEqual(0, result.Items.Count);
    }

    [TestMethod]
    public async Task SearchAsync_WithNoEntitlements_ReturnsEmptyWithoutUpstreamCall()
    {
        var directory = new FakePersonDirectory();
        var entitlements = new FakeEntitlementStore();
        var upstream = new FakeUpstreamRecordSource();
        var service = CreateService(directory, entitlements, upstream, new FakePersonCache());

        var result = await service.SearchAsync("records-reader", "Person", 1, 20, CancellationToken.None);

        Assert.AreEqual(0, result.TotalItems);
        Assert.AreEqual(0, result.Items.Count);
        Assert.AreEqual(0, upstream.SearchCalls);
    }

    [TestMethod]
    public async Task SearchAsync_ChecksEntitlementsForCandidateIdsOnly()
    {
        var directory = new FakePersonDirectory();
        directory.UpstreamByConsumer["PER-000001"] = "A-100001";
        directory.UpstreamByConsumer["PER-000002"] = "A-100002";
        var entitlements = new FakeEntitlementStore();
        entitlements.Entitled.Add("PER-000001");
        entitlements.Entitled.Add("PER-000002");
        entitlements.Entitled.Add("PER-000999");
        var upstream = new FakeUpstreamRecordSource
        {
            Search = _ =>
            [
                CreateRecord("A-100001", "Zulu", "Person", Exposure()),
                CreateRecord("A-100002", "Alpha", "Person", Exposure())
            ]
        };
        var service = CreateService(directory, entitlements, upstream, new FakePersonCache());

        var result = await service.SearchAsync("records-reader", "Person", 1, 20, CancellationToken.None);

        Assert.AreEqual(2, result.TotalItems);
        Assert.AreEqual(1, entitlements.BatchCalls);
        CollectionAssert.AreEquivalent(
            new[] { "PER-000001", "PER-000002" },
            entitlements.LastCandidateIds);
    }

    private static PersonQueryService CreateService(
        FakePersonDirectory directory,
        FakeEntitlementStore entitlements,
        FakeUpstreamRecordSource upstream,
        FakePersonCache cache,
        TimeSpan? freshTtl = null) =>
        new(
            directory,
            entitlements,
            upstream,
            cache,
            new FakeTimeProvider(Now),
            freshTtl ?? TimeSpan.FromSeconds(60));

    private static CachedPersonData Cached(string personId, DateTimeOffset fetchedAt) =>
        new(
            new PersonSummary(
                personId,
                "Cached Person",
                new DateOnly(1980, 1, 1),
                1,
                new DateOnly(2000, 1, 2)),
            [
                new Exposure(
                    ExposureType.BurnPit,
                    "Camp Victory",
                    new DateOnly(2000, 1, 1),
                    new DateOnly(2000, 1, 2),
                    Confidence.Confirmed)
            ],
            fetchedAt);

    private static UpstreamRecord CreateRecord(
        string recordId,
        string firstName,
        string lastName,
        params UpstreamExposure[] exposures) =>
        new()
        {
            RecordId = recordId,
            FirstName = firstName,
            LastName = lastName,
            RecordStatus = 1,
            DateOfBirth = JsonSerializer.SerializeToElement("01/01/1980"),
            ServicePeriods =
            [
                new UpstreamServicePeriod
                {
                    StartDate = JsonSerializer.SerializeToElement("01/01/2000"),
                    EndDate = JsonSerializer.SerializeToElement("01/01/2010"),
                    Exposures = exposures.ToList()
                }
            ]
        };

    private static UpstreamExposure Exposure(
        int typeCode = 1,
        string location = "Camp Victory",
        string startDate = "01/01/2000",
        string endDate = "01/02/2000",
        int confidenceCode = 1) =>
        new()
        {
            TypeCode = typeCode,
            Location = location,
            StartDate = JsonSerializer.SerializeToElement(startDate),
            EndDate = JsonSerializer.SerializeToElement(endDate),
            ConfidenceCode = confidenceCode
        };

    private sealed class FakePersonDirectory : IPersonDirectory
    {
        public Dictionary<string, string> UpstreamByConsumer { get; } = new(StringComparer.Ordinal);

        public Task<string?> GetUpstreamIdAsync(string consumerPersonId, CancellationToken cancellationToken) =>
            Task.FromResult(UpstreamByConsumer.TryGetValue(consumerPersonId, out var upstreamId)
                ? upstreamId
                : null);

        public Task<string?> GetConsumerIdAsync(string upstreamPersonId, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(UpstreamByConsumer.FirstOrDefault(
                pair => string.Equals(pair.Value, upstreamPersonId, StringComparison.Ordinal)).Key);

        public Task<IReadOnlyDictionary<string, string>> GetConsumerIdsAsync(
            IReadOnlyCollection<string> upstreamPersonIds,
            CancellationToken cancellationToken)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var upstreamId in upstreamPersonIds)
            {
                var consumerId = UpstreamByConsumer.FirstOrDefault(
                    pair => string.Equals(pair.Value, upstreamId, StringComparison.Ordinal)).Key;
                if (consumerId is not null)
                {
                    result[upstreamId] = consumerId;
                }
            }

            return Task.FromResult<IReadOnlyDictionary<string, string>>(result);
        }
    }

    private sealed class FakeEntitlementStore : IEntitlementStore
    {
        public HashSet<string> Entitled { get; } = new(StringComparer.Ordinal);

        public int IsEntitledCalls { get; private set; }

        public Task<bool> IsEntitledAsync(
            string clientId,
            string consumerPersonId,
            CancellationToken cancellationToken)
        {
            IsEntitledCalls++;
            return Task.FromResult(Entitled.Contains(consumerPersonId));
        }

        public int HasAnyCalls { get; private set; }

        public int BatchCalls { get; private set; }

        public string[]? LastCandidateIds { get; private set; }

        public Task<bool> HasAnyEntitlementAsync(
            string clientId,
            CancellationToken cancellationToken)
        {
            HasAnyCalls++;
            return Task.FromResult(Entitled.Count > 0);
        }

        public Task<IReadOnlySet<string>> GetEntitledConsumerIdsAsync(
            string clientId,
            IReadOnlyCollection<string> consumerPersonIds,
            CancellationToken cancellationToken)
        {
            BatchCalls++;
            LastCandidateIds = consumerPersonIds.ToArray();
            return Task.FromResult<IReadOnlySet<string>>(
                Entitled.Where(consumerPersonIds.Contains).ToHashSet(StringComparer.Ordinal));
        }
    }

    private sealed class FakeUpstreamRecordSource : IUpstreamRecordSource
    {
        public Func<string, UpstreamRecord?> GetRecord { get; init; } = _ => null;

        public Func<string, IReadOnlyList<UpstreamRecord>> Search { get; init; } = _ => [];

        public int GetRecordCalls { get; private set; }

        public int SearchCalls { get; private set; }

        public Task<UpstreamRecord?> GetRecordAsync(
            string upstreamPersonId,
            CancellationToken cancellationToken)
        {
            GetRecordCalls++;
            return Task.FromResult(GetRecord(upstreamPersonId));
        }

        public Task<IReadOnlyList<UpstreamRecord>> SearchAsync(
            string query,
            CancellationToken cancellationToken)
        {
            SearchCalls++;
            return Task.FromResult(Search(query));
        }
    }

    private sealed class FakePersonCache : IPersonCache
    {
        public Dictionary<string, CachedPersonData> Entries { get; } = new(StringComparer.Ordinal);

        public int GetCalls { get; private set; }

        public int SetCalls { get; private set; }

        public Task RemoveAsync(string consumerPersonId, CancellationToken cancellationToken)
        {
            Entries.Remove(consumerPersonId);
            return Task.CompletedTask;
        }

        public Task<CachedPersonData?> GetAsync(
            string consumerPersonId,
            CancellationToken cancellationToken)
        {
            GetCalls++;
            return Task.FromResult(Entries.TryGetValue(consumerPersonId, out var data) ? data : null);
        }

        public Task SetAsync(
            string consumerPersonId,
            CachedPersonData data,
            CancellationToken cancellationToken)
        {
            SetCalls++;
            Entries[consumerPersonId] = data;
            return Task.CompletedTask;
        }
    }
}
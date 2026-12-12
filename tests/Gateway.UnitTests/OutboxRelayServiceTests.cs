using Gateway.Core.Ports;
using Gateway.Infrastructure.Outbox;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gateway.UnitTests;

[TestClass]
public sealed class OutboxRelayServiceTests
{
    [TestMethod]
    public async Task ProcessPendingOnceAsync_MarksEachMessageSent()
    {
        var store = new FakeOutboxStore(
            Message("msg-1", attempts: 0),
            Message("msg-2", attempts: 0));
        var relay = CreateRelay(store);

        await relay.ProcessPendingOnceAsync(CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "msg-1", "msg-2" }, store.SentIds);
        Assert.AreEqual(0, store.FailedCalls.Count);
    }

    [TestMethod]
    public async Task ProcessPendingOnceAsync_MarksFailedAndContinuesOnError()
    {
        var store = new FakeOutboxStore(
            Message("msg-1", attempts: 2),
            Message("msg-2", attempts: 0));
        store.FailOnSent.Add("msg-1");
        var relay = CreateRelay(store);

        await relay.ProcessPendingOnceAsync(CancellationToken.None);

        Assert.AreEqual(1, store.FailedCalls.Count);
        Assert.AreEqual("msg-1", store.FailedCalls[0].Id);
        Assert.AreEqual(2, store.FailedCalls[0].Attempts);
        CollectionAssert.AreEqual(new[] { "msg-2" }, store.SentIds);
    }

    private static OutboxRelayService CreateRelay(FakeOutboxStore store)
    {
        var services = new ServiceCollection()
            .AddSingleton<IOutboxStore>(store)
            .BuildServiceProvider();
        return new OutboxRelayService(
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<OutboxRelayService>.Instance);
    }

    private static OutboxMessage Message(string id, int attempts) =>
        new(id, "audit", "{}", "corr-1", attempts);

    private sealed class FakeOutboxStore(params OutboxMessage[] pending) : IOutboxStore
    {
        public HashSet<string> FailOnSent { get; } = new(StringComparer.Ordinal);

        public List<string> SentIds { get; } = [];

        public List<(string Id, string Error, int Attempts)> FailedCalls { get; } = [];

        public Task<IReadOnlyList<OutboxMessage>> GetPendingOutboxAsync(
            int batchSize,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OutboxMessage>>(pending);

        public Task MarkOutboxSentAsync(string id, CancellationToken cancellationToken)
        {
            if (FailOnSent.Contains(id))
            {
                throw new InvalidOperationException("Delivery failed.");
            }

            SentIds.Add(id);
            return Task.CompletedTask;
        }

        public Task MarkOutboxFailedAsync(
            string id,
            string error,
            int attempts,
            CancellationToken cancellationToken)
        {
            FailedCalls.Add((id, error, attempts));
            return Task.CompletedTask;
        }
    }
}
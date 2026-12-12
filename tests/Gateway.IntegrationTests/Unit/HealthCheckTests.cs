using System.Net;

using Gateway.Api.Health;
using Gateway.Core.Ports;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gateway.IntegrationTests.Unit;

[TestClass]
public sealed class HealthCheckTests
{
    private static readonly HealthCheckContext Context = new();

    [TestMethod]
    public async Task StoreHealthCheck_HealthyStore_ReturnsHealthy()
    {
        var check = new StoreHealthCheck(new FakeStoreHealthCheck(_ => Task.FromResult(true)));

        var result = await check.CheckHealthAsync(Context);

        Assert.AreEqual(HealthStatus.Healthy, result.Status);
    }

    [TestMethod]
    public async Task StoreHealthCheck_UnhealthyStore_ReturnsUnhealthy()
    {
        var check = new StoreHealthCheck(new FakeStoreHealthCheck(_ => Task.FromResult(false)));

        var result = await check.CheckHealthAsync(Context);

        Assert.AreEqual(HealthStatus.Unhealthy, result.Status);
    }

    [TestMethod]
    public async Task StoreHealthCheck_ThrowingStore_ReturnsUnhealthy()
    {
        var check = new StoreHealthCheck(new FakeStoreHealthCheck(
            _ => Task.FromException<bool>(new InvalidOperationException("db gone."))));

        var result = await check.CheckHealthAsync(Context);

        Assert.AreEqual(HealthStatus.Unhealthy, result.Status);
    }

    [TestMethod]
    public async Task UpstreamHealthCheck_Reachable_ReturnsHealthy()
    {
        var check = new UpstreamHealthCheck(new FakeUpstreamProbe(_ => Task.FromResult(true)));

        var result = await check.CheckHealthAsync(Context);

        Assert.AreEqual(HealthStatus.Healthy, result.Status);
    }

    [TestMethod]
    public async Task UpstreamHealthCheck_Unreachable_ReturnsDegraded()
    {
        var check = new UpstreamHealthCheck(new FakeUpstreamProbe(_ => Task.FromResult(false)));

        var result = await check.CheckHealthAsync(Context);

        Assert.AreEqual(HealthStatus.Degraded, result.Status);
    }

    [TestMethod]
    public async Task UpstreamHealthCheck_ThrowingProbe_ReturnsDegraded()
    {
        var check = new UpstreamHealthCheck(new FakeUpstreamProbe(
            _ => Task.FromException<bool>(new InvalidOperationException("probe failed."))));

        var result = await check.CheckHealthAsync(Context);

        Assert.AreEqual(HealthStatus.Degraded, result.Status);
    }

    [TestMethod]
    public async Task IdentityHealthCheck_DiscoveryReachable_ReturnsHealthy()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var check = CreateIdentityCheck(handler, authority: "https://idp.example/realms/api-showcase");

        var result = await check.CheckHealthAsync(Context);

        Assert.AreEqual(HealthStatus.Healthy, result.Status);
        StringAssert.EndsWith(handler.LastRequestUri, "/.well-known/openid-configuration");
    }

    [TestMethod]
    public async Task IdentityHealthCheck_DiscoveryErrorStatus_ReturnsUnhealthy()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var check = CreateIdentityCheck(
            handler,
            authority: "https://idp.example/realms/api-showcase",
            metadataAddress: "https://idp.example/custom-discovery");

        var result = await check.CheckHealthAsync(Context);

        Assert.AreEqual(HealthStatus.Unhealthy, result.Status);
        Assert.AreEqual("https://idp.example/custom-discovery", handler.LastRequestUri);
    }

    [TestMethod]
    public async Task IdentityHealthCheck_DiscoveryRequestThrows_ReturnsUnhealthy()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("unreachable."));
        var check = CreateIdentityCheck(handler, authority: "https://idp.example/realms/api-showcase");

        var result = await check.CheckHealthAsync(Context);

        Assert.AreEqual(HealthStatus.Unhealthy, result.Status);
    }

    [TestMethod]
    public async Task IdentityHealthCheck_NoDiscoveryAddress_ReturnsUnhealthyWithoutRequest()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var check = CreateIdentityCheck(handler, authority: null);

        var result = await check.CheckHealthAsync(Context);

        Assert.AreEqual(HealthStatus.Unhealthy, result.Status);
        Assert.IsFalse(handler.Called);
    }

    private static IdentityHealthCheck CreateIdentityCheck(
        HttpMessageHandler handler,
        string? authority,
        string? metadataAddress = null)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (authority is not null)
        {
            values["Authentication:Authority"] = authority;
        }

        if (metadataAddress is not null)
        {
            values["Authentication:MetadataAddress"] = metadataAddress;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new IdentityHealthCheck(
            new StubHttpClientFactory(handler),
            configuration,
            NullLogger<IdentityHealthCheck>.Instance);
    }

    private sealed class FakeStoreHealthCheck(Func<CancellationToken, Task<bool>> probe) : IStoreHealthCheck
    {
        public Task<bool> IsHealthyAsync(CancellationToken cancellationToken) => probe(cancellationToken);
    }

    private sealed class FakeUpstreamProbe(Func<CancellationToken, Task<bool>> probe) : IUpstreamHealthProbe
    {
        public Task<bool> IsHealthyAsync(CancellationToken cancellationToken) => probe(cancellationToken);
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public bool Called { get; private set; }

        public string? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Called = true;
            LastRequestUri = request.RequestUri?.ToString();
            return Task.FromResult(responder(request));
        }
    }
}
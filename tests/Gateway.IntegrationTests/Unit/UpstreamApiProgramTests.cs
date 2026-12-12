using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

using Gateway.IntegrationTests.Support;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

using Upstream.Api;

namespace Gateway.IntegrationTests.Unit;

// Exercises the shipped Upstream.Api program (its real Program.cs, RecordStore,
// and correlation middleware) instead of the TestUpstream reimplementation used
// by the gateway integration tests. The host is TestServer, so Kestrel mTLS
// wiring is covered separately by UpstreamCertificateLoaderTests and by the
// gateway suite's stub; the endpoint/store logic here is the real thing.
[TestClass]
public sealed class UpstreamApiProgramTests
{
    private static TestCertificates _certificates = null!;
    private static UpstreamTestFactory _factory = null!;
    private static HttpClient _client = null!;
    private static string _directory = string.Empty;

    [ClassInitialize]
    public static void ClassInitialize(TestContext _)
    {
        _certificates = new TestCertificates();
        _directory = Path.Combine(Path.GetTempPath(), $"upstream-program-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);

        var serverCertPath = Path.Combine(_directory, "upstream.crt");
        var serverKeyPath = Path.Combine(_directory, "upstream.key");
        File.WriteAllText(serverCertPath, _certificates.Server.ExportCertificatePem());
        File.WriteAllText(
            serverKeyPath,
            _certificates.Server.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem());

        // The upstream program reads Tls/Seed configuration immediately after
        // CreateBuilder, before WAF in-memory sources are layered, so supply
        // the paths via environment variables (layered after appsettings).
        Environment.SetEnvironmentVariable("Tls__ServerCertificatePath", serverCertPath);
        Environment.SetEnvironmentVariable("Tls__ServerKeyPath", serverKeyPath);
        Environment.SetEnvironmentVariable("Tls__CaCertificatePath", _certificates.CaCertPath);
        Environment.SetEnvironmentVariable(
            "Seed__Path",
            Path.Combine(AppContext.BaseDirectory, "seed", "upstream-persons.json"));

        _factory = new UpstreamTestFactory(serverCertPath, serverKeyPath, _certificates.CaCertPath);
        _client = _factory.CreateClient();
    }

    [ClassCleanup]
    public static void ClassCleanup()
    {
        Environment.SetEnvironmentVariable("Tls__ServerCertificatePath", null);
        Environment.SetEnvironmentVariable("Tls__ServerKeyPath", null);
        Environment.SetEnvironmentVariable("Tls__CaCertificatePath", null);
        Environment.SetEnvironmentVariable("Seed__Path", null);
        _client?.Dispose();
        _factory?.Dispose();
        _certificates?.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task HealthLive_ReturnsOkAndPreservesValidCorrelationId()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation("X-Correlation-ID", "test-corr-123");

        using var response = await _client.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("test-corr-123", response.Headers.GetValues("X-Correlation-ID").Single());
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("ok", document.RootElement.GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task HealthLive_GeneratesCorrelationIdWhenMissing()
    {
        using var response = await _client.GetAsync("/health/live");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var correlationId = response.Headers.GetValues("X-Correlation-ID").Single();
        Assert.AreEqual(32, correlationId.Length);
    }

    [TestMethod]
    public async Task HealthLive_ReplacesOverlongCorrelationId()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation("X-Correlation-ID", new string('x', 129));

        using var response = await _client.SendAsync(request);

        var correlationId = response.Headers.GetValues("X-Correlation-ID").Single();
        Assert.AreEqual(32, correlationId.Length);
    }

    [TestMethod]
    public async Task GetRecord_ExistingId_ReturnsRecordCaseInsensitively()
    {
        using var response = await _client.GetAsync("/internal/records/a-100001");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("A-100001", document.RootElement.GetProperty("recordId").GetString());
    }

    [TestMethod]
    public async Task GetRecord_UnknownId_Returns404()
    {
        using var response = await _client.GetAsync("/internal/records/NOPE-999999");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    [TestMethod]
    public async Task Search_ByNameFragment_ReturnsMatches()
    {
        using var response = await _client.GetAsync("/internal/records?name=Farrell");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = document.RootElement.GetProperty("items");
        Assert.IsTrue(items.GetArrayLength() >= 1);
        foreach (var item in items.EnumerateArray())
        {
            // UpstreamRecord.FullName is [JsonIgnore]; the wire shape is split names.
            var lastName = item.GetProperty("lastName").GetString();
            Assert.IsTrue(lastName?.Contains("Farrell", StringComparison.OrdinalIgnoreCase) == true);
        }
    }

    [TestMethod]
    public async Task Search_WithoutName_ReturnsAllRecords()
    {
        using var response = await _client.GetAsync("/internal/records");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual(200, document.RootElement.GetProperty("items").GetArrayLength());
    }

    private sealed class UpstreamTestFactory(
        string serverCertPath,
        string serverKeyPath,
        string caCertPath) : WebApplicationFactory<UpstreamMarker>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            var seedPath = Path.Combine(AppContext.BaseDirectory, "seed", "upstream-persons.json");
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Tls:ServerCertificatePath"] = serverCertPath,
                    ["Tls:ServerKeyPath"] = serverKeyPath,
                    ["Tls:CaCertificatePath"] = caCertPath,
                    ["Seed:Path"] = seedPath
                });
            });
        }
    }
}
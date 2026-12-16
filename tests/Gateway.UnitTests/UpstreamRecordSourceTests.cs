using System.Net;
using System.Text;

using Gateway.Core.Ports;
using Gateway.Core.Upstream;
using Gateway.Infrastructure.Upstream;

using Microsoft.Extensions.Logging.Abstractions;

using Polly.CircuitBreaker;

namespace Gateway.UnitTests;

[TestClass]
public sealed class UpstreamRecordSourceTests
{
    private const string RecordJson = """
        {"recordId":"A-100001","firstName":"Avery","lastName":"Castillo","dateOfBirth":"01/01/1980","servicePeriods":[],"recordStatus":1}
        """;

    [TestMethod]
    public async Task GetRecordAsync_NotFound_ReturnsNull()
    {
        var source = CreateSource(new StubHandler(_ => Response(HttpStatusCode.NotFound, "{}")));

        var record = await source.GetRecordAsync("A-100001", CancellationToken.None);

        Assert.IsNull(record);
    }

    [TestMethod]
    public async Task GetRecordAsync_ValidRecord_ReturnsRecordAndPropagatesCorrelationId()
    {
        string? correlationId = null;
        var source = CreateSource(new StubHandler(request =>
        {
            correlationId = request.Headers.TryGetValues("X-Correlation-ID", out var values)
                ? values.Single()
                : null;
            return Response(HttpStatusCode.OK, RecordJson);
        }));

        var record = await source.GetRecordAsync("A-100001", CancellationToken.None);

        Assert.IsNotNull(record);
        Assert.AreEqual("A-100001", record.RecordId);
        Assert.AreEqual("corr-test-1", correlationId);
    }

    [TestMethod]
    [DataRow("[null]")]
    [DataRow("[{}]")]
    [DataRow("[{\"exposures\":null}]")]
    [DataRow("[{\"exposures\":[null]}]")]
    public async Task InvalidNestedCollections_RejectSingleRecordAndSearch(string periods)
    {
        var invalid = RecordJson.Replace("[]", periods, StringComparison.Ordinal);
        var source = CreateSource(new StubHandler(request =>
            Response(HttpStatusCode.OK, request.RequestUri!.Query.Length == 0 ? invalid : $"{{\"items\":[{invalid}]}}")));

        await Assert.ThrowsExactlyAsync<UpstreamContractException>(() => source.GetRecordAsync("A-100001", CancellationToken.None));
        await Assert.ThrowsExactlyAsync<UpstreamContractException>(() => source.SearchAsync("Castillo", CancellationToken.None));
    }

    [TestMethod]
    public async Task SearchAsync_NullResultEntry_ThrowsContractException()
    {
        var source = CreateSource(new StubHandler(_ => Response(HttpStatusCode.OK, """{"items":[null]}""")));

        await Assert.ThrowsExactlyAsync<UpstreamContractException>(() => source.SearchAsync("Castillo", CancellationToken.None));
    }

    [TestMethod]
    public async Task GetRecordAsync_RateLimited_ThrowsRateLimited()
    {
        var source = CreateSource(new StubHandler(_ => Response(HttpStatusCode.TooManyRequests, "{}")));

        var exception = await Assert.ThrowsExactlyAsync<UpstreamUnavailableException>(
            () => source.GetRecordAsync("A-100001", CancellationToken.None));

        Assert.AreEqual(UpstreamFailureKind.RateLimited, exception.Kind);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.InternalServerError, UpstreamFailureKind.BadGateway)]
    [DataRow(HttpStatusCode.Unauthorized, UpstreamFailureKind.AccessDenied)]
    [DataRow(HttpStatusCode.Forbidden, UpstreamFailureKind.AccessDenied)]
    [DataRow(HttpStatusCode.RequestTimeout, UpstreamFailureKind.Unavailable)]
    public async Task GetRecordAsync_IdentifiesFailureKind(HttpStatusCode status, UpstreamFailureKind expected)
    {
        var source = CreateSource(new StubHandler(_ => Response(status, "{}")));

        var exception = await Assert.ThrowsExactlyAsync<UpstreamUnavailableException>(
            () => source.GetRecordAsync("A-100001", CancellationToken.None));

        Assert.AreEqual(expected, exception.Kind);
    }

    [TestMethod]
    public async Task GetRecordAsync_Other4xx_ThrowsRejected()
    {
        var source = CreateSource(new StubHandler(_ => Response(HttpStatusCode.BadRequest, "{}")));

        var exception = await Assert.ThrowsExactlyAsync<UpstreamUnavailableException>(
            () => source.GetRecordAsync("A-100001", CancellationToken.None));

        Assert.AreEqual(UpstreamFailureKind.Rejected, exception.Kind);
    }

    [TestMethod]
    public async Task GetRecordAsync_InvalidJson_ThrowsContractException()
    {
        var source = CreateSource(new StubHandler(_ => Response(HttpStatusCode.OK, "not json")));

        await Assert.ThrowsExactlyAsync<UpstreamContractException>(
            () => source.GetRecordAsync("A-100001", CancellationToken.None));
    }

    [TestMethod]
    public async Task GetRecordAsync_HttpRequestException_ThrowsUnavailable()
    {
        var source = CreateSource(new StubHandler(_ => throw new HttpRequestException("connection refused.")));

        var exception = await Assert.ThrowsExactlyAsync<UpstreamUnavailableException>(
            () => source.GetRecordAsync("A-100001", CancellationToken.None));

        Assert.AreEqual(UpstreamFailureKind.Unavailable, exception.Kind);
    }

    [TestMethod]
    public async Task GetRecordAsync_Timeout_ThrowsUnavailable()
    {
        var source = CreateSource(new StubHandler(_ => throw new TaskCanceledException("timed out.")));

        var exception = await Assert.ThrowsExactlyAsync<UpstreamUnavailableException>(
            () => source.GetRecordAsync("A-100001", CancellationToken.None));

        Assert.AreEqual(UpstreamFailureKind.Unavailable, exception.Kind);
    }

    [TestMethod]
    public async Task GetRecordAsync_BrokenCircuit_ThrowsUnavailable()
    {
        var source = CreateSource(new StubHandler(_ => throw new BrokenCircuitException()));

        var exception = await Assert.ThrowsExactlyAsync<UpstreamUnavailableException>(
            () => source.GetRecordAsync("A-100001", CancellationToken.None));

        Assert.AreEqual(UpstreamFailureKind.Unavailable, exception.Kind);
    }

    [TestMethod]
    public async Task SearchAsync_ValidEnvelope_ReturnsItems()
    {
        var source = CreateSource(new StubHandler(_ =>
            Response(HttpStatusCode.OK, $"{{\"items\":[{RecordJson}]}}")));

        var items = await source.SearchAsync("Castillo", CancellationToken.None);

        Assert.AreEqual(1, items.Count);
        Assert.AreEqual("A-100001", items[0].RecordId);
    }

    [TestMethod]
    public async Task SearchAsync_ServerError_ThrowsBadGateway()
    {
        var source = CreateSource(new StubHandler(_ => Response(HttpStatusCode.BadGateway, "{}")));

        var exception = await Assert.ThrowsExactlyAsync<UpstreamUnavailableException>(
            () => source.SearchAsync("Castillo", CancellationToken.None));

        Assert.AreEqual(UpstreamFailureKind.BadGateway, exception.Kind);
    }

    [TestMethod]
    public async Task SearchAsync_NotFound_ThrowsRejected()
    {
        // Unlike GetRecordAsync, search has no 404-means-null case.
        var source = CreateSource(new StubHandler(_ => Response(HttpStatusCode.NotFound, "{}")));

        var exception = await Assert.ThrowsExactlyAsync<UpstreamUnavailableException>(
            () => source.SearchAsync("Castillo", CancellationToken.None));

        Assert.AreEqual(UpstreamFailureKind.Rejected, exception.Kind);
    }

    [TestMethod]
    public async Task SearchAsync_InvalidJson_ThrowsContractException()
    {
        var source = CreateSource(new StubHandler(_ => Response(HttpStatusCode.OK, "not json")));

        await Assert.ThrowsExactlyAsync<UpstreamContractException>(
            () => source.SearchAsync("Castillo", CancellationToken.None));
    }

    private static UpstreamRecordSource CreateSource(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler, disposeHandler: false)
        {
            BaseAddress = new Uri("https://upstream.test/")
        };
        return new UpstreamRecordSource(
            client,
            new FakeCorrelationContext("corr-test-1"),
            NullLogger<UpstreamRecordSource>.Instance);
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class FakeCorrelationContext(string? current) : ICorrelationContext
    {
        public string? Current => current;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
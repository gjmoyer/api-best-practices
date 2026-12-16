using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Gateway.Api.Contracts;
using Gateway.IntegrationTests.Support;

using Json.Schema;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Gateway.IntegrationTests;

[TestClass]
public sealed class GatewayBehaviorTests : IntegrationTestBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [TestMethod]
    public async Task AuthorizedRead_ReturnsCanonicalSummary_AndAuditsSuccess()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);

        using var response = await client.GetAsync("/v1/persons/PER-000001");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.IsTrue(response.Headers.Contains("X-Correlation-ID"));
        var body = await response.Content.ReadFromJsonAsync<PersonSummaryResponse>(JsonOptions);
        Assert.IsNotNull(body);
        Assert.AreEqual("PER-000001", body.PersonId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(body.FullName));
        Assert.IsTrue(body.ExposureCount >= 0);

        var audit = await factory.QueryAuditAsync("success");
        Assert.IsTrue(audit.Any(row => row.PersonId == "PER-000001" && row.ClientId == KeycloakTestServer.ReaderClientId));
    }

    [TestMethod]
    public async Task SensitiveResponses_SetNoStoreCacheHeaders()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);

        using var person = await client.GetAsync("/v1/persons/PER-000001");
        using var exposures = await client.GetAsync("/v2/persons/PER-000001/exposures");
        using var search = await client.GetAsync("/v1/persons?query=Marcus&page=1&pageSize=5");

        foreach (var response in new[] { person, exposures, search })
        {
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.IsTrue(response.Headers.CacheControl?.NoStore == true);
        }
    }

    [TestMethod]
    public async Task MissingToken_Returns401ProblemDetails()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/v1/persons/PER-000001");

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemResponse>(JsonOptions);
        Assert.IsNotNull(problem);
        Assert.AreEqual(401, problem.Status);
        Assert.AreEqual("authentication_required", problem.Code);
    }

    [TestMethod]
    public async Task WrongScope_Returns403_AndAuditsDeniedAccess()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.NoScopeClientId);

        using var response = await client.GetAsync("/v1/persons/PER-000001");

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        var audit = await factory.QueryAuditAsync("denied");
        Assert.IsTrue(audit.Any(row => row.PersonId == "PER-000001" && row.ClientId == KeycloakTestServer.NoScopeClientId));
    }

    [TestMethod]
    public async Task NonEntitledPerson_Returns404_AndAuditsNotFound()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.LimitedClientId);

        using var response = await client.GetAsync("/v1/persons/PER-000100");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        var audit = await factory.QueryAuditAsync("not_found");
        Assert.IsTrue(audit.Any(row => row.PersonId == "PER-000100" && row.ClientId == KeycloakTestServer.LimitedClientId));
    }

    [TestMethod]
    public async Task Search_ReturnsEntitledResults_AndAuditsEachReturnedRecord()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);

        using var response = await client.GetAsync("/v1/persons?query=Marcus&page=1&pageSize=5");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<SearchResponse>(JsonOptions);
        Assert.IsNotNull(body);
        Assert.IsTrue(body.Items.Count > 0);
        Assert.IsTrue(body.Items.All(item => int.Parse(item.PersonId[4..], System.Globalization.CultureInfo.InvariantCulture) <= 150));

        var audit = await factory.QueryAuditAsync("success");
        Assert.IsTrue(audit.Count >= body.Items.Count);
    }

    [TestMethod]
    public async Task Exposures_V2GroupsByType_WhileV1IsFlat()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);

        using var v1Response = await client.GetAsync("/v1/persons/PER-000001/exposures");
        using var v2Response = await client.GetAsync("/v2/persons/PER-000001/exposures");

        Assert.AreEqual(HttpStatusCode.OK, v1Response.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, v2Response.StatusCode);

        var v1 = await v1Response.Content.ReadFromJsonAsync<ExposureListResponse>(JsonOptions);
        var v2 = await v2Response.Content.ReadFromJsonAsync<ExposureGroupsResponse>(JsonOptions);
        Assert.IsNotNull(v1);
        Assert.IsNotNull(v2);
        Assert.AreEqual(v1.Exposures.Count, v2.ExposureGroups.Sum(group => group.Exposures.Count));
    }

    [TestMethod]
    public async Task CorrectionRequest_IsIdempotent_AndConflictsOnDifferentBody()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);
        var key = $"test-{Guid.NewGuid():N}";

        using var first = await PostCorrectionAsync(client, "/v1/persons/PER-000001/correction-requests", key, "The record has an incorrect location.");
        Assert.AreEqual(HttpStatusCode.Created, first.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<CorrectionStatusResponse>(JsonOptions);
        Assert.IsNotNull(firstBody);

        using var replay = await PostCorrectionAsync(client, "/v1/persons/PER-000001/correction-requests", key, "The record has an incorrect location.");
        Assert.AreEqual(HttpStatusCode.Created, replay.StatusCode);
        Assert.AreEqual("true", replay.Headers.GetValues("Idempotency-Replayed").Single());
        var replayBody = await replay.Content.ReadFromJsonAsync<CorrectionStatusResponse>(JsonOptions);
        Assert.AreEqual(firstBody.RequestId, replayBody?.RequestId);

        Assert.AreEqual(1L, await factory.CountCorrectionsAsync());

        using var conflict = await PostCorrectionAsync(client, "/v1/persons/PER-000001/correction-requests", key, "A different reason entirely.");
        Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.AreEqual(1L, await factory.CountCorrectionsAsync());

        var conflictAudits = await factory.QueryAuditAsync("idempotency_conflict");
        Assert.AreEqual(1, conflictAudits.Count);
        Assert.AreEqual(409, conflictAudits[0].StatusCode);
        Assert.AreEqual("PER-000001", conflictAudits[0].PersonId);
    }

    [TestMethod]
    public async Task CorrectionRequest_EquivalentRoutesReplayOnce_PerVersionAndRetentionWindow()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        using var factory = CreateFactory(timeProvider: clock);
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);
        const string path = "/v1/persons/PER-000001/correction-requests";
        const string reason = "The record has an incorrect location.";
        const string key = "route-retry";

        using var first = await PostCorrectionAsync(client, path, key, reason);
        Assert.AreEqual(HttpStatusCode.Created, first.StatusCode);
        var original = await first.Content.ReadAsStringAsync();
        foreach (var alias in new[] { path + "/", "/V1/Persons/PER-000001/Correction-Requests" })
        {
            using var replay = await PostCorrectionAsync(client, alias, key, reason);
            Assert.AreEqual(HttpStatusCode.Created, replay.StatusCode);
            Assert.AreEqual("true", replay.Headers.GetValues("Idempotency-Replayed").Single());
            Assert.AreEqual(first.Headers.Location, replay.Headers.Location);
            Assert.AreEqual(original, await replay.Content.ReadAsStringAsync());
            Assert.IsTrue((await factory.QueryAuditAsync("replayed")).Any(row => row.Endpoint == alias));
        }

        using var conflict = await PostCorrectionAsync(client, path + "/", key, "Another valid reason.");
        Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.AreEqual(1L, await factory.CountCorrectionsAsync());
        Assert.AreEqual(1L, await factory.CountCorrectionEventsAsync());

        using var v2 = await PostCorrectionAsync(client, "/v2/persons/PER-000001/correction-requests", key, reason);
        Assert.AreEqual(HttpStatusCode.Created, v2.StatusCode);
        StringAssert.StartsWith(v2.Headers.Location!.ToString(), "/v2/correction-requests/");
        Assert.AreEqual(2L, await factory.CountCorrectionsAsync());

        clock.Advance(TimeSpan.FromHours(24));
        using var next = await PostCorrectionAsync(client, path, key, reason);
        Assert.AreEqual(HttpStatusCode.Created, next.StatusCode);
        Assert.AreNotEqual(first.Headers.Location, next.Headers.Location);
        Assert.AreEqual(3L, await factory.CountCorrectionEventsAsync());
    }

    [TestMethod]
    public async Task CorrectionRequest_RequiresIdempotencyKey()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);

        using var response = await client.PostAsync(
            "/v1/persons/PER-000001/correction-requests",
            new StringContent("""{"reason":"A valid reason of sufficient length."}""", Encoding.UTF8, "application/json"));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemResponse>(JsonOptions);
        Assert.AreEqual("idempotency_key_required", problem?.Code);
        Assert.AreEqual(0L, await factory.CountCorrectionsAsync());
    }

    [TestMethod]
    public async Task CorrectionRequest_ShortReason_Returns400AndCreatesNothing()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);

        using var response = await PostCorrectionAsync(
            client,
            "/v1/persons/PER-000001/correction-requests",
            $"short-{Guid.NewGuid():N}",
            "short");

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "Reason must be between 10 and 2000 characters.");
        Assert.AreEqual(0L, await factory.CountCorrectionsAsync());
    }

    [TestMethod]
    public async Task MalformedJson_Returns400ProblemDetails()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/persons/PER-000001/correction-requests")
        {
            Content = new StringContent("{ not json", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Idempotency-Key", $"malformed-{Guid.NewGuid():N}");

        using var response = await client.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.IsNotNull(problem);
        Assert.AreEqual(400, problem.Status);
        Assert.AreEqual("bad_request", problem.Code);
        Assert.IsFalse(string.IsNullOrWhiteSpace(problem.CorrelationId));
        Assert.AreEqual(0L, await factory.CountCorrectionsAsync());
    }

    [TestMethod]
    public async Task MalformedJson_InDevelopment_Returns400ProblemDetails()
    {
        using var factory = CreateFactory(environment: "Development");
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/persons/PER-000001/correction-requests")
        {
            Content = new StringContent("{ not json", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Idempotency-Key", $"malformed-development-{Guid.NewGuid():N}");

        using var response = await client.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.IsNotNull(problem);
        Assert.AreEqual(400, problem.Status);
        Assert.AreEqual("bad_request", problem.Code);
        Assert.IsFalse(string.IsNullOrWhiteSpace(problem.CorrelationId));
    }

    [TestMethod]
    public async Task InvalidQueryParameter_Returns400ProblemDetails()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);

        using var response = await client.GetAsync("/v1/persons?query=Marcus&page=abc");

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.IsNotNull(problem);
        Assert.AreEqual(400, problem.Status);
        Assert.AreEqual("bad_request", problem.Code);
        Assert.IsFalse(string.IsNullOrWhiteSpace(problem.CorrelationId));
    }

    [TestMethod]
    public async Task Search_PageAboveCap_Returns400ProblemDetails()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);

        using var response = await client.GetAsync("/v1/persons?query=Marcus&page=10001");

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        StringAssert.Contains(await response.Content.ReadAsStringAsync(), "Page must be 10000 or less.");
    }

    [TestMethod]
    public async Task InvalidContentType_Returns415ProblemDetails()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/persons/PER-000001/correction-requests")
        {
            Content = new StringContent(
                """{"reason":"A valid reason of sufficient length."}""",
                Encoding.UTF8,
                "text/plain")
        };
        request.Headers.Add("Idempotency-Key", $"content-type-{Guid.NewGuid():N}");

        using var response = await client.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.IsNotNull(problem);
        Assert.AreEqual(415, problem.Status);
        Assert.AreEqual("unsupported_media_type", problem.Code);
        Assert.IsFalse(string.IsNullOrWhiteSpace(problem.CorrelationId));
    }

    [TestMethod]
    public async Task MethodNotAllowed_Returns405ProblemDetails()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);

        using var response = await client.DeleteAsync("/v1/persons/PER-000001");

        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.IsNotNull(problem);
        Assert.AreEqual(405, problem.Status);
        Assert.AreEqual("method_not_allowed", problem.Code);
        Assert.IsFalse(string.IsNullOrWhiteSpace(problem.CorrelationId));
    }

    [TestMethod]
    public async Task ReadScope_CannotCreateCorrections()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.ReaderClientId);

        using var response = await PostCorrectionAsync(
            client,
            "/v1/persons/PER-000001/correction-requests",
            $"read-only-{Guid.NewGuid():N}",
            "The record has an incorrect location.");

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.AreEqual(0L, await factory.CountCorrectionsAsync());
        var audit = await factory.QueryAuditAsync("denied");
        Assert.IsTrue(audit.Any(row => row.ClientId == KeycloakTestServer.ReaderClientId));
    }

    [TestMethod]
    public async Task CorrectionRequest_OnNonEntitledPerson_CreatesNothing_AndAuditsNotFound()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);

        using var response = await PostCorrectionAsync(
            client,
            "/v1/persons/PER-000160/correction-requests",
            $"nonentitled-{Guid.NewGuid():N}",
            "The record has an incorrect location.");

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.AreEqual(0L, await factory.CountCorrectionsAsync());
        var audit = await factory.QueryAuditAsync("not_found");
        Assert.IsTrue(audit.Any(row => row.PersonId == "PER-000160"));
    }

    [TestMethod]
    public async Task SameIdempotencyKey_ForDifferentPeople_CreatesBothRequests()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);
        var key = $"person-scope-{Guid.NewGuid():N}";
        const string reason = "The record has an incorrect location.";

        using var first = await PostCorrectionAsync(
            client, "/v1/persons/PER-000001/correction-requests", key, reason);
        using var second = await PostCorrectionAsync(
            client, "/v1/persons/PER-000002/correction-requests", key, reason);

        Assert.AreEqual(HttpStatusCode.Created, first.StatusCode);
        Assert.AreEqual(HttpStatusCode.Created, second.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<CorrectionStatusResponse>(JsonOptions);
        var secondBody = await second.Content.ReadFromJsonAsync<CorrectionStatusResponse>(JsonOptions);
        Assert.AreNotEqual(firstBody?.RequestId, secondBody?.RequestId);
        Assert.AreEqual(2L, await factory.CountCorrectionsAsync());
    }

    [TestMethod]
    public async Task CorrectionCreation_ReturnsLocation_AndOwnerCanReadIt()
    {
        using var factory = CreateFactory();
        using var writer = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);

        using var created = await PostCorrectionAsync(
            writer,
            "/v1/persons/PER-000001/correction-requests",
            $"location-{Guid.NewGuid():N}",
            "The record has an incorrect location.");

        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var location = created.Headers.Location?.ToString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(location));
        var createdBody = await created.Content.ReadFromJsonAsync<CorrectionStatusResponse>(JsonOptions);
        Assert.IsNotNull(createdBody);
        Assert.AreEqual("PER-000001", createdBody.PersonId);
        Assert.AreEqual("submitted", createdBody.Status);
        Assert.IsTrue(createdBody.CreatedAt > DateTimeOffset.MinValue);

        using var fetched = await writer.GetAsync(location);
        Assert.AreEqual(HttpStatusCode.OK, fetched.StatusCode);
        var body = await fetched.Content.ReadFromJsonAsync<CorrectionStatusResponse>(JsonOptions);
        Assert.IsNotNull(body);
        Assert.AreEqual("submitted", body.Status);
        Assert.AreEqual("PER-000001", body.PersonId);

        var audit = await factory.QueryAuditAsync("success");
        Assert.IsTrue(audit.Any(row => row.PersonId == "PER-000001" && row.Endpoint == location));

        using var reader = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.ReaderClientId);
        using var forbidden = await reader.GetAsync(location);
        Assert.AreEqual(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [TestMethod]
    public async Task CorrectionRead_UnknownId_Returns404AndAuditsNotFound()
    {
        using var factory = CreateFactory();
        using var writer = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);
        var path = $"/v1/correction-requests/{Guid.NewGuid():N}";

        using var response = await writer.GetAsync(path);

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.AreEqual("correction_not_found", problem?.Code);

        var audit = await factory.QueryAuditAsync("not_found");
        Assert.IsTrue(audit.Any(row => row.Endpoint == path));
    }

    [TestMethod]
    public async Task CorrectionRead_AuditFailure_Returns503()
    {
        using var factory = CreateFactory();
        using var writer = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);

        using var created = await PostCorrectionAsync(
            writer,
            "/v1/persons/PER-000001/correction-requests",
            $"audit-read-{Guid.NewGuid():N}",
            "The record has an incorrect location.");
        var location = created.Headers.Location?.ToString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(location));

        await factory.ExecuteSqlAsync("DROP TABLE audit_log;");

        using var fetched = await writer.GetAsync(location);
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, fetched.StatusCode);
        var problem = await fetched.Content.ReadFromJsonAsync<ProblemResponse>(JsonOptions);
        Assert.AreEqual("audit_unavailable", problem?.Code);
    }

    [TestMethod]
    public async Task StaleCache_IsServedAndMarked_WhenUpstreamFails()
    {
        using var factory = CreateFactory(freshSeconds: 0);
        using var client = await CreateAuthorizedClientAsync(factory);

        using var warm = await client.GetAsync("/v1/persons/PER-000001");
        Assert.AreEqual(HttpStatusCode.OK, warm.StatusCode);

        IntegrationEnvironment.Upstream.Scenario = UpstreamScenario.Timeout;
        await Task.Delay(TimeSpan.FromSeconds(1));

        using var stale = await client.GetAsync("/v1/persons/PER-000001");

        Assert.AreEqual(HttpStatusCode.OK, stale.StatusCode);
        Assert.AreEqual("true", stale.Headers.GetValues("X-Data-Stale").Single());
        Assert.IsTrue(int.Parse(stale.Headers.GetValues("X-Data-Age").Single()) >= 1);
        var audit = await factory.QueryAuditAsync("stale");
        Assert.IsTrue(audit.Any(row => row.PersonId == "PER-000001"));
    }

    [TestMethod]
    [DataRow(UpstreamScenario.Missing, HttpStatusCode.NotFound)]
    [DataRow(UpstreamScenario.Forbidden, HttpStatusCode.BadGateway)]
    public async Task MissingOrDeniedRecord_IsEvictedBeforeSubsequentOutage(UpstreamScenario scenario, HttpStatusCode expected)
    {
        using var factory = CreateFactory(freshSeconds: 0);
        using var client = await CreateAuthorizedClientAsync(factory);
        const string path = "/v1/persons/PER-000001";
        using var warm = await client.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.OK, warm.StatusCode);

        IntegrationEnvironment.Upstream.Scenario = scenario;
        using var refused = await client.GetAsync(path);
        Assert.AreEqual(expected, refused.StatusCode);
        Assert.IsFalse(refused.Headers.Contains("X-Data-Stale"));

        IntegrationEnvironment.Upstream.Scenario = UpstreamScenario.Error;
        using var failed = await client.GetAsync(path);
        // Retries may trip the circuit before the last attempt. Neither path may serve the evicted row.
        Assert.IsTrue(failed.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable);
        Assert.IsTrue((await ReadProblemAsync(failed))?.Code is "upstream_bad_gateway" or "upstream_unavailable");
        Assert.IsFalse(failed.Headers.Contains("X-Data-Stale"));
        Assert.AreEqual(0, (await factory.QueryAuditAsync("stale")).Count);
    }

    [TestMethod]
    public async Task UpstreamThrottling_WithWarmCache_ReturnsRetryAfter()
    {
        using var factory = CreateFactory(freshSeconds: 0);
        using var client = await CreateAuthorizedClientAsync(factory);
        const string path = "/v1/persons/PER-000001";
        using var warm = await client.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.OK, warm.StatusCode);
        IntegrationEnvironment.Upstream.Scenario = UpstreamScenario.RateLimited;
        using var throttled = await client.GetAsync(path);

        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, throttled.StatusCode);
        Assert.AreEqual(TimeSpan.FromSeconds(1), throttled.Headers.RetryAfter?.Delta);
        Assert.AreEqual("upstream_rate_limited", (await ReadProblemAsync(throttled))?.Code);
        Assert.IsFalse(throttled.Headers.Contains("X-Data-Stale"));
    }

    [TestMethod]
    [DataRow(UpstreamScenario.WrongRecord, "/v1/persons/PER-000001")]
    [DataRow(UpstreamScenario.WrongRecord, "/v2/persons/PER-000001/exposures")]
    [DataRow(UpstreamScenario.MissingPeriods, "/v1/persons/PER-000001")]
    [DataRow(UpstreamScenario.NullPeriods, "/v1/persons/PER-000001")]
    public async Task InvalidRecord_ReturnsCorrelated502_AndDoesNotPopulateCache(UpstreamScenario scenario, string path)
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);
        client.DefaultRequestHeaders.Add("X-Correlation-ID", "bad-record");
        IntegrationEnvironment.Upstream.Scenario = scenario;
        using var invalid = await client.GetAsync(path);

        Assert.AreEqual(HttpStatusCode.BadGateway, invalid.StatusCode);
        var problem = await ReadProblemAsync(invalid);
        Assert.AreEqual("upstream_contract_violation", problem?.Code);
        Assert.AreEqual("bad-record", invalid.Headers.GetValues("X-Correlation-ID").Single());
        Assert.AreEqual("bad-record", problem?.CorrelationId);
        var audit = (await factory.QueryAuditAsync("contract_error")).Single();
        Assert.AreEqual("bad-record", audit.CorrelationId);
        Assert.AreEqual("PER-000001", audit.PersonId);

        IntegrationEnvironment.Upstream.Scenario = UpstreamScenario.Normal;
        var result = await client.GetFromJsonAsync<PersonSummaryResponse>("/v1/persons/PER-000001", JsonOptions);
        Assert.AreEqual("Marcus P. Farrell", result?.FullName);
        Assert.AreEqual(3, result?.ExposureCount);
    }

    [TestMethod]
    public async Task SchemaDrift_Returns502_WithoutLeakingUpstreamDetails()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);
        IntegrationEnvironment.Upstream.Scenario = UpstreamScenario.SchemaDrift;

        using var response = await client.GetAsync("/v1/persons/PER-000002");

        Assert.AreEqual(HttpStatusCode.BadGateway, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        StringAssert.Contains(body, "upstream_contract_violation");
        Assert.IsFalse(body.Contains("not-a-date", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task PartialPayload_Returns502_WithoutLeakingUpstreamDetails()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);
        IntegrationEnvironment.Upstream.Scenario = UpstreamScenario.Partial;

        using var response = await client.GetAsync("/v1/persons/PER-000004");

        Assert.AreEqual(HttpStatusCode.BadGateway, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemResponse>(JsonOptions);
        Assert.AreEqual("upstream_contract_violation", problem?.Code);
    }

    [TestMethod]
    public async Task UpstreamTimeout_WithColdCache_Returns503()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);
        IntegrationEnvironment.Upstream.Scenario = UpstreamScenario.Timeout;

        using var response = await client.GetAsync("/v1/persons/PER-000004");

        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemResponse>(JsonOptions);
        Assert.AreEqual("upstream_unavailable", problem?.Code);
    }

    [TestMethod]
    public async Task CircuitBreaker_OpensUnderRepeatedUpstreamFailures()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);
        IntegrationEnvironment.Upstream.Scenario = UpstreamScenario.Error;

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 7; i++)
        {
            using var response = await client.GetAsync("/v1/persons/PER-000050");
            statuses.Add(response.StatusCode);
        }

        Assert.IsTrue(statuses.Contains(HttpStatusCode.ServiceUnavailable),
            $"Expected a circuit-open 503, got: {string.Join(", ", statuses)}");
    }

    [TestMethod]
    public async Task RateLimit_Returns429WithRetryAfter()
    {
        using var factory = CreateFactory(rateLimit: 3);
        using var client = await CreateAuthorizedClientAsync(factory);

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            using var response = await client.GetAsync("/v1/persons/PER-000001");
            statuses.Add(response.StatusCode);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                Assert.IsTrue(response.Headers.Contains("Retry-After"));
                var problem = await response.Content.ReadFromJsonAsync<ProblemResponse>(JsonOptions);
                Assert.AreEqual("rate_limited", problem?.Code);
            }
        }

        Assert.IsTrue(statuses.Contains(HttpStatusCode.TooManyRequests));
    }

    [TestMethod]
    public async Task WrongScopeRequests_AreRateLimitedBeforeAuditFlooding()
    {
        using var factory = CreateFactory(rateLimit: 2);
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.NoScopeClientId);

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            using var response = await client.GetAsync("/v1/persons/PER-000001");
            statuses.Add(response.StatusCode);
        }

        Assert.IsTrue(statuses.Contains(HttpStatusCode.TooManyRequests));
        Assert.AreEqual(2, statuses.Count(status => status == HttpStatusCode.Forbidden));
        Assert.AreEqual(2, (await factory.QueryAuditAsync("denied")).Count);
    }

    [TestMethod]
    public async Task UpstreamFailure_DegradesReadiness_ButStaleCacheStillServes()
    {
        using var factory = CreateFactory(freshSeconds: 0);
        using var client = await CreateAuthorizedClientAsync(factory);

        using var warm = await client.GetAsync("/v1/persons/PER-000001");
        Assert.AreEqual(HttpStatusCode.OK, warm.StatusCode);

        IntegrationEnvironment.Upstream.Scenario = UpstreamScenario.Error;

        using var ready = await client.GetAsync("/health/ready");
        Assert.AreEqual(HttpStatusCode.OK, ready.StatusCode);
        StringAssert.Contains(await ready.Content.ReadAsStringAsync(), "Degraded");

        using var stale = await client.GetAsync("/v1/persons/PER-000001");
        Assert.AreEqual(HttpStatusCode.OK, stale.StatusCode);
        Assert.AreEqual("true", stale.Headers.GetValues("X-Data-Stale").Single());
    }

    [TestMethod]
    public async Task AuditFailure_OnSuccessfulRead_Returns503()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);
        await factory.ExecuteSqlAsync("DROP TABLE audit_log;");

        using var response = await client.GetAsync("/v1/persons/PER-000003");

        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemResponse>(JsonOptions);
        Assert.AreEqual("audit_unavailable", problem?.Code);
        Assert.AreEqual(problem?.CorrelationId, response.Headers.GetValues("X-Correlation-ID").Single());

        using var ready = await client.GetAsync("/health/ready");
        using var live = await client.GetAsync("/health/live");
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, live.StatusCode);
    }

    [TestMethod]
    public async Task AuditFailure_OnDeniedRead_StillReturns403()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.NoScopeClientId);
        await factory.ExecuteSqlAsync("DROP TABLE audit_log;");

        using var response = await client.GetAsync("/v1/persons/PER-000003");

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [TestMethod]
    public async Task ConcurrentCorrectionRequests_WithSameKey_CreateOneRequest()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory, KeycloakTestServer.WriterClientId);
        var key = $"concurrent-{Guid.NewGuid():N}";
        const string reason = "The record has an incorrect location.";

        var first = PostCorrectionAsync(client, "/v1/persons/PER-000001/correction-requests", key, reason);
        var second = PostCorrectionAsync(client, "/v1/persons/PER-000001/correction-requests", key, reason);

        await Task.WhenAll(first, second);
        using var firstResponse = await first;
        using var secondResponse = await second;

        Assert.AreEqual(HttpStatusCode.Created, firstResponse.StatusCode);
        Assert.AreEqual(HttpStatusCode.Created, secondResponse.StatusCode);
        Assert.AreEqual(1L, await factory.CountCorrectionsAsync());
    }

    [TestMethod]
    public async Task Upstream_RejectsConnectionsWithoutClientCertificate()
    {
        var baseUrl = IntegrationEnvironment.Upstream.BaseUrl;

        using var withoutCertificate = IntegrationEnvironment.Certificates.CreateDirectClient(includeClientCertificate: false);
        try
        {
            using var response = await withoutCertificate.GetAsync($"{baseUrl}/health/live");
            Assert.AreNotEqual(HttpStatusCode.OK, response.StatusCode);
        }
        catch (HttpRequestException)
        {
            // TLS handshake rejection is the expected outcome.
        }

        using var withCertificate = IntegrationEnvironment.Certificates.CreateDirectClient(includeClientCertificate: true);
        using var success = await withCertificate.GetAsync($"{baseUrl}/health/live");

        Assert.AreEqual(HttpStatusCode.OK, success.StatusCode);
    }

    [TestMethod]
    public async Task Upstream_RejectsCertificateWithUnpinnedIdentity()
    {
        var baseUrl = IntegrationEnvironment.Upstream.BaseUrl;
        using var impostor = IntegrationEnvironment.Certificates.CreateDirectClient(
            IntegrationEnvironment.Certificates.ImpostorClient);

        try
        {
            using var response = await impostor.GetAsync($"{baseUrl}/health/live");
            Assert.AreNotEqual(HttpStatusCode.OK, response.StatusCode);
        }
        catch (HttpRequestException)
        {
            // TLS handshake rejection is the expected outcome.
        }
    }

    [TestMethod]
    public async Task PersonResponse_ValidatesAgainstOpenApiSchema()
    {
        using var factory = CreateFactory();
        using var client = await CreateAuthorizedClientAsync(factory);

        using var openApi = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var componentSchema = openApi.RootElement
            .GetProperty("components")
            .GetProperty("schemas")
            .GetProperty("PersonSummaryResponse")
            .GetRawText();
        var schema = JsonSchema.FromText(componentSchema);

        var responseJson = await client.GetStringAsync("/v1/persons/PER-000001");
        using var instance = JsonDocument.Parse(responseJson);
        var evaluation = schema.Evaluate(instance.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });

        Assert.IsTrue(evaluation.IsValid, "The person response did not validate against the OpenAPI schema.");
    }

    [TestMethod]
    public async Task Readiness_ReportsHealthy()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/ready");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        StringAssert.Contains(body, "Healthy");
    }

    [TestMethod]
    public async Task ProductionEnvironment_HidesDocsAndHealthDetails()
    {
        using var factory = CreateFactory(environment: "Production");
        using var client = factory.CreateClient();

        using var openApi = await client.GetAsync("/openapi/v1.json");
        using var scalar = await client.GetAsync("/scalar");
        using var ready = await client.GetAsync("/health/ready");

        Assert.AreEqual(HttpStatusCode.NotFound, openApi.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, scalar.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, ready.StatusCode);
        var body = await ready.Content.ReadAsStringAsync();
        StringAssert.Contains(body, "Healthy");
        Assert.IsFalse(body.Contains("checks", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task OpenApiDocuments_ExposeBothVersionedContracts()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var v1 = await client.GetAsync("/openapi/v1.json");
        using var v2 = await client.GetAsync("/openapi/v2.json");

        Assert.AreEqual(HttpStatusCode.OK, v1.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, v2.StatusCode);

        using var v1Document = JsonDocument.Parse(await v1.Content.ReadAsStringAsync());
        using var v2Document = JsonDocument.Parse(await v2.Content.ReadAsStringAsync());

        Assert.IsTrue(v1Document.RootElement.GetProperty("paths").TryGetProperty("/v1/persons/{personId}", out _));
        Assert.IsTrue(v1Document.RootElement.GetProperty("paths").TryGetProperty("/v1/persons/{personId}/correction-requests", out _));
        Assert.IsTrue(v2Document.RootElement.GetProperty("paths").TryGetProperty("/v2/persons/{personId}/exposures", out _));

        foreach (var document in new[] { v1Document.RootElement, v2Document.RootElement })
        {
            var version = document.GetProperty("info").GetProperty("version").GetString();
            var post = document.GetProperty("paths").GetProperty($"/{version}/persons/{{personId}}/correction-requests").GetProperty("post");
            var key = post.GetProperty("parameters").EnumerateArray()
                .Single(parameter => parameter.GetProperty("name").GetString() == "Idempotency-Key");
            Assert.AreEqual("header", key.GetProperty("in").GetString());
            Assert.IsTrue(key.GetProperty("required").GetBoolean());
            Assert.AreEqual("^[A-Za-z0-9._:-]{1,128}$", key.GetProperty("schema").GetProperty("pattern").GetString());
            var headers = post.GetProperty("responses").GetProperty("201").GetProperty("headers");
            Assert.IsTrue(headers.GetProperty("Location").GetProperty("required").GetBoolean());
            Assert.AreEqual("boolean", headers.GetProperty("Idempotency-Replayed").GetProperty("schema").GetProperty("type").GetString());
            var reason = document.GetProperty("components").GetProperty("schemas").GetProperty("CorrectionRequest")
                .GetProperty("properties").GetProperty("reason");
            Assert.AreEqual(10, reason.GetProperty("minLength").GetInt32());
            Assert.AreEqual(2000, reason.GetProperty("maxLength").GetInt32());

            var scheme = document
                .GetProperty("components")
                .GetProperty("securitySchemes")
                .GetProperty("bearerAuth");
            Assert.AreEqual("http", scheme.GetProperty("type").GetString());
            Assert.AreEqual("bearer", scheme.GetProperty("scheme").GetString());
            Assert.AreEqual("JWT", scheme.GetProperty("bearerFormat").GetString());

            var security = document.GetProperty("security");
            Assert.IsTrue(security.GetArrayLength() > 0);
            Assert.IsTrue(security[0].TryGetProperty("bearerAuth", out _));
        }
    }

    private static async Task<ProblemResponse?> ReadProblemAsync(HttpResponseMessage response)
    {
        Assert.AreEqual("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return await response.Content.ReadFromJsonAsync<ProblemResponse>(JsonOptions);
    }

    private static async Task<HttpResponseMessage> PostCorrectionAsync(
        HttpClient client,
        string path,
        string key,
        string reason)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { reason }, JsonOptions),
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private sealed record ProblemResponse(int Status, string? Code, string? CorrelationId);
}
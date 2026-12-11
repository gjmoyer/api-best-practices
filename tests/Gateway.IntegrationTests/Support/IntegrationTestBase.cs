using System.Net.Http.Headers;

namespace Gateway.IntegrationTests.Support;

public abstract class IntegrationTestBase
{
    [TestInitialize]
    public void ResetUpstreamScenario() => IntegrationEnvironment.Upstream.Reset();

    protected static GatewayTestFactory CreateFactory(
        int rateLimit = 1000,
        int freshSeconds = 60,
        TimeProvider? timeProvider = null,
        string environment = "Testing") =>
        new(IntegrationEnvironment.Upstream, IntegrationEnvironment.Certificates,
            IntegrationEnvironment.Keycloak, rateLimit, freshSeconds, timeProvider, environment);

    protected static async Task<HttpClient> CreateAuthorizedClientAsync(
        GatewayTestFactory factory,
        string clientId = KeycloakTestServer.ReaderClientId)
    {
        var client = factory.CreateClient();
        var token = await IntegrationEnvironment.Keycloak.GetTokenAsync(clientId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
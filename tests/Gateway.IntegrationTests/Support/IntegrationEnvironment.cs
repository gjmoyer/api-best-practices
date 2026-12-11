using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Gateway.IntegrationTests.Support;

[TestClass]
public sealed class IntegrationEnvironment
{
    public static TestCertificates Certificates { get; private set; } = null!;
    public static TestUpstream Upstream { get; private set; } = null!;
    public static KeycloakTestServer Keycloak { get; private set; } = null!;

    [AssemblyInitialize]
    public static async Task Initialize(TestContext testContext)
    {
        Certificates = new TestCertificates();
        Upstream = await TestUpstream.StartAsync(Certificates);
        Keycloak = await KeycloakTestServer.StartAsync();
    }

    [AssemblyCleanup]
    public static async Task Cleanup()
    {
        if (Keycloak is not null)
        {
            await Keycloak.DisposeAsync();
        }

        if (Upstream is not null)
        {
            await Upstream.DisposeAsync();
        }

        Certificates?.Dispose();
    }
}
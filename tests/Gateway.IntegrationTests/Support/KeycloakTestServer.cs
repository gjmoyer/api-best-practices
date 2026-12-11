using System.Net;
using System.Net.Sockets;
using System.Text.Json;

using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace Gateway.IntegrationTests.Support;

public sealed class KeycloakTestServer : IAsyncDisposable
{
    public const string ReaderClientId = "records-reader";
    public const string LimitedClientId = "records-reader-limited";
    public const string WriterClientId = "records-writer";
    public const string NoScopeClientId = "records-no-scope";
    public const string ReaderSecret = "test-reader-secret";
    public const string LimitedSecret = "test-limited-secret";
    public const string WriterSecret = "test-writer-secret";
    public const string NoScopeSecret = "test-no-scope-secret";
    public const string Realm = "api-showcase";

    private readonly IContainer _container;
    private readonly HttpClient _httpClient = new();
    private readonly Dictionary<string, string> _tokenCache = new(StringComparer.Ordinal);

    private KeycloakTestServer(IContainer container, string baseUrl)
    {
        _container = container;
        BaseUrl = baseUrl;
    }

    public string BaseUrl { get; }
    public string Authority => $"{BaseUrl}/realms/{Realm}";

    public static async Task<KeycloakTestServer> StartAsync(CancellationToken cancellationToken = default)
    {
        var realmPath = await RenderRealmAsync(cancellationToken);
        var port = GetFreePort();
        var baseUrl = $"http://localhost:{port}";

        var container = new ContainerBuilder("quay.io/keycloak/keycloak:26.4.7")
            .WithPortBinding(port, 8080)
            .WithCommand("start-dev", "--import-realm")
            .WithEnvironment("KC_BOOTSTRAP_ADMIN_USERNAME", "admin")
            .WithEnvironment("KC_BOOTSTRAP_ADMIN_PASSWORD", "admin")
            .WithEnvironment("KC_HOSTNAME", baseUrl)
            .WithEnvironment("KC_HOSTNAME_STRICT", "false")
            .WithEnvironment("KC_HTTP_ENABLED", "true")
            .WithBindMount(realmPath, "/opt/keycloak/data/import/realm.json")
            .WithWaitStrategy(Wait.ForUnixContainer()
                .UntilHttpRequestIsSucceeded(request => request
                    .ForPort(8080)
                    .ForPath($"/realms/{Realm}/.well-known/openid-configuration")))
            .Build();

        await container.StartAsync(cancellationToken);
        return new KeycloakTestServer(container, baseUrl);
    }

    public async Task<string> GetTokenAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (_tokenCache.TryGetValue(clientId, out var cached))
        {
            return cached;
        }

        var secret = clientId switch
        {
            ReaderClientId => ReaderSecret,
            LimitedClientId => LimitedSecret,
            WriterClientId => WriterSecret,
            NoScopeClientId => NoScopeSecret,
            _ => throw new ArgumentOutOfRangeException(nameof(clientId), clientId, "Unknown test client.")
        };

        using var response = await _httpClient.PostAsync(
            $"{Authority}/protocol/openid-connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = secret
            }),
            cancellationToken);

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Keycloak token request failed: {(int)response.StatusCode} {body}");
        }

        using var document = JsonDocument.Parse(body);
        var token = document.RootElement.GetProperty("access_token").GetString()
            ?? throw new InvalidOperationException("Keycloak returned no access token.");
        _tokenCache[clientId] = token;
        return token;
    }

    public async ValueTask DisposeAsync()
    {
        _httpClient.Dispose();
        await _container.DisposeAsync();
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<string> RenderRealmAsync(CancellationToken cancellationToken)
    {
        var templatePath = Path.Combine(AppContext.BaseDirectory, "deploy", "realm.template.json");
        var json = await File.ReadAllTextAsync(templatePath, cancellationToken);
        json = json
            .Replace("${RECORDS_READER_SECRET}", ReaderSecret, StringComparison.Ordinal)
            .Replace("${RECORDS_READER_LIMITED_SECRET}", LimitedSecret, StringComparison.Ordinal)
            .Replace("${RECORDS_WRITER_SECRET}", WriterSecret, StringComparison.Ordinal)
            .Replace("${RECORDS_NO_SCOPE_SECRET}", NoScopeSecret, StringComparison.Ordinal);

        var directory = Path.Combine(Path.GetTempPath(), $"gateway-test-realm-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "realm.json");
        await File.WriteAllTextAsync(path, json, cancellationToken);
        return path;
    }
}
using Gateway.Api;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Gateway.IntegrationTests.Support;

public sealed class GatewayTestFactory : WebApplicationFactory<ApiMarker>
{
    private readonly string _databasePath;
    private readonly TestUpstream _upstream;
    private readonly TestCertificates _certificates;
    private readonly KeycloakTestServer _keycloak;
    private readonly int _rateLimit;
    private readonly int _freshSeconds;
    private readonly string _environment;
    private readonly TimeProvider _timeProvider;

    public GatewayTestFactory(
        TestUpstream upstream,
        TestCertificates certificates,
        KeycloakTestServer keycloak,
        int rateLimit = 1000,
        int freshSeconds = 60,
        TimeProvider? timeProvider = null,
        string environment = "Testing")
    {
        _upstream = upstream;
        _certificates = certificates;
        _keycloak = keycloak;
        _rateLimit = rateLimit;
        _freshSeconds = freshSeconds;
        _environment = environment;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _databasePath = Path.Combine(Path.GetTempPath(), $"gateway-integration-{Guid.NewGuid():N}.db");
        FakeTime = timeProvider as FakeTimeProvider;
    }

    public FakeTimeProvider? FakeTime { get; }
    public string DatabasePath => _databasePath;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var seedPath = Path.Combine(AppContext.BaseDirectory, "seed", "upstream-persons.json");
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Store:Provider"] = "Sqlite",
                ["Store:ConnectionString"] = $"Data Source={_databasePath}",
                ["Store:SeedPath"] = seedPath,
                ["Store:EntitlementCounts:records-reader"] = "150",
                ["Store:EntitlementCounts:records-reader-limited"] = "50",
                ["Store:EntitlementCounts:records-writer"] = "150",
                ["Upstream:BaseUrl"] = _upstream.BaseUrl,
                ["Upstream:ClientCertificatePath"] = _certificates.ClientCertPath,
                ["Upstream:ClientKeyPath"] = _certificates.ClientKeyPath,
                ["Upstream:CaCertificatePath"] = _certificates.CaCertPath,
                ["Upstream:TimeoutSeconds"] = "5",
                ["Authentication:Authority"] = _keycloak.Authority,
                ["Authentication:MetadataAddress"] = string.Empty,
                ["Authentication:Audience"] = "api-showcase-gateway",
                ["Authentication:RequireHttpsMetadata"] = "false",
                ["RateLimiting:PermitLimitPerMinute"] = _rateLimit.ToString(),
                ["Cache:FreshSeconds"] = _freshSeconds.ToString()
            });
        });

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(_timeProvider);
        });
    }

    public async Task<IReadOnlyList<AuditRow>> QueryAuditAsync(string? outcome = null)
    {
        await using var connection = new SqliteConnection($"Data Source={_databasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = outcome is null
            ? "SELECT outcome, status_code, person_id, client_id, endpoint, correlation_id FROM audit_log ORDER BY occurred_at"
            : "SELECT outcome, status_code, person_id, client_id, endpoint, correlation_id FROM audit_log WHERE outcome = $outcome ORDER BY occurred_at";
        if (outcome is not null)
        {
            command.Parameters.AddWithValue("$outcome", outcome);
        }

        var rows = new List<AuditRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new AuditRow(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5)));
        }

        return rows;
    }

    public async Task ExecuteSqlAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={_databasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    public Task<long> CountCorrectionsAsync() => CountAsync("SELECT COUNT(1) FROM correction_requests");

    public Task<long> CountCorrectionEventsAsync() =>
        CountAsync("SELECT COUNT(1) FROM outbox_messages WHERE event_type = 'correction_requested'");

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={_databasePath}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)(await command.ExecuteScalarAsync() ?? 0L);
    }
}

public sealed record AuditRow(string Outcome, int StatusCode, string? PersonId, string ClientId, string Endpoint, string CorrelationId);
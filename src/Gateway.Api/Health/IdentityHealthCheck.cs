using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Gateway.Api.Health;

public sealed class IdentityHealthCheck(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<IdentityHealthCheck> logger) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var metadataAddress = configuration["Authentication:MetadataAddress"];
        var authority = configuration["Authentication:Authority"];

        var discoveryUrl = !string.IsNullOrWhiteSpace(metadataAddress)
            ? metadataAddress
            : authority is null
                ? null
                : authority.TrimEnd('/') + "/.well-known/openid-configuration";

        if (string.IsNullOrWhiteSpace(discoveryUrl))
        {
            return HealthCheckResult.Unhealthy("Identity discovery address is not configured.");
        }

        try
        {
            using var client = httpClientFactory.CreateClient("identity-health");
            using var response = await client.GetAsync(discoveryUrl, cancellationToken);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy("Identity discovery document is reachable.")
                : HealthCheckResult.Unhealthy($"Identity discovery returned HTTP {(int)response.StatusCode}.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Identity health probe failed.");
            return HealthCheckResult.Unhealthy("Identity discovery is unreachable.");
        }
    }
}
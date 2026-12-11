using Gateway.Core.Ports;

using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Gateway.Api.Health;

public sealed class StoreHealthCheck(IStoreHealthCheck store) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await store.IsHealthyAsync(cancellationToken)
                ? HealthCheckResult.Healthy("Store is reachable.")
                : HealthCheckResult.Unhealthy("Store health probe failed.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("Store health probe failed.");
        }
    }
}
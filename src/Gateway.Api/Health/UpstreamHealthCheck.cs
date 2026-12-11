using Gateway.Core.Ports;

using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Gateway.Api.Health;

public sealed class UpstreamHealthCheck(IUpstreamHealthProbe probe) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await probe.IsHealthyAsync(cancellationToken)
                ? HealthCheckResult.Healthy("Upstream is reachable over mTLS.")
                : HealthCheckResult.Degraded("Upstream is unavailable; stale cache remains available.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return HealthCheckResult.Degraded("Upstream is unavailable; stale cache remains available.");
        }
    }
}
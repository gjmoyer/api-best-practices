using Gateway.Core.Ports;

using Microsoft.Extensions.Logging;

namespace Gateway.Infrastructure.Upstream;

public sealed class UpstreamHealthProbe(
    IHttpClientFactory httpClientFactory,
    ICorrelationContext correlationContext,
    ILogger<UpstreamHealthProbe> logger) : IUpstreamHealthProbe
{
    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var client = httpClientFactory.CreateClient("upstream-health");
            using var request = new HttpRequestMessage(HttpMethod.Get, "health/live");
            if (correlationContext.Current is { Length: > 0 } correlationId)
            {
                request.Headers.TryAddWithoutValidation("X-Correlation-ID", correlationId);
            }

            using var response = await client.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Upstream health probe failed.");
            return false;
        }
    }
}
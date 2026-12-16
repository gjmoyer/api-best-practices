using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Gateway.Core.Ports;
using Gateway.Core.Upstream;

using Microsoft.Extensions.Logging;

using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Gateway.Infrastructure.Upstream;

public sealed class UpstreamRecordSource(
    HttpClient httpClient,
    ICorrelationContext correlationContext,
    ILogger<UpstreamRecordSource> logger) : IUpstreamRecordSource
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true
    };

    public async Task<UpstreamRecord?> GetRecordAsync(string upstreamPersonId, CancellationToken cancellationToken)
    {
        try
        {
            using var request = CreateRequest($"internal/records/{Uri.EscapeDataString(upstreamPersonId)}");
            using var response = await httpClient.SendAsync(request, cancellationToken);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw FailureForStatus("Upstream record lookup", response.StatusCode);
            }

            var record = await response.Content.ReadFromJsonAsync<UpstreamRecord>(JsonOptions, cancellationToken);
            if (record is null || !string.Equals(record.RecordId, upstreamPersonId, StringComparison.Ordinal))
            {
                throw new UpstreamContractException("Upstream did not return the requested record.");
            }

            ValidateRecord(record);
            return record;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            logger.LogWarning(exception, "Upstream record lookup timed out.");
            throw new UpstreamUnavailableException("Upstream record lookup timed out.", UpstreamFailureKind.Unavailable, exception);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Upstream record lookup failed.");
            throw new UpstreamUnavailableException("Upstream record lookup failed.", UpstreamFailureKind.Unavailable, exception);
        }
        catch (Exception exception) when (exception is BrokenCircuitException or TimeoutRejectedException)
        {
            logger.LogWarning(exception, "Upstream record lookup was rejected by the resilience pipeline.");
            throw new UpstreamUnavailableException("Upstream record lookup is temporarily unavailable.", UpstreamFailureKind.Unavailable, exception);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Upstream returned invalid JSON.");
            throw new UpstreamContractException("Upstream returned invalid JSON.");
        }
    }

    public async Task<IReadOnlyList<UpstreamRecord>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        try
        {
            using var request = CreateRequest($"internal/records?name={Uri.EscapeDataString(query)}");
            using var response = await httpClient.SendAsync(request, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw FailureForStatus("Upstream search", response.StatusCode);
            }

            var envelope = await response.Content.ReadFromJsonAsync<SearchEnvelope>(JsonOptions, cancellationToken);
            var items = envelope?.Items ?? throw new UpstreamContractException("Upstream search response was empty.");
            foreach (var item in items)
            {
                ValidateRecord(item);
            }

            return items;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception)
        {
            logger.LogWarning(exception, "Upstream search timed out.");
            throw new UpstreamUnavailableException("Upstream search timed out.", UpstreamFailureKind.Unavailable, exception);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Upstream search failed.");
            throw new UpstreamUnavailableException("Upstream search failed.", UpstreamFailureKind.Unavailable, exception);
        }
        catch (Exception exception) when (exception is BrokenCircuitException or TimeoutRejectedException)
        {
            logger.LogWarning(exception, "Upstream search was rejected by the resilience pipeline.");
            throw new UpstreamUnavailableException("Upstream search is temporarily unavailable.", UpstreamFailureKind.Unavailable, exception);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Upstream returned invalid JSON.");
            throw new UpstreamContractException("Upstream returned invalid JSON.");
        }
    }

    // Nullability annotations apply to properties, but not individual JSON array elements.
    private static void ValidateRecord(UpstreamRecord? record)
    {
        if (record is null || string.IsNullOrWhiteSpace(record.RecordId) ||
            string.IsNullOrWhiteSpace(record.FirstName) || string.IsNullOrWhiteSpace(record.LastName) ||
            record.ServicePeriods.Any(period => period is null || period.Exposures.Any(exposure => exposure is null)))
        {
            throw new UpstreamContractException("Upstream returned an incomplete record.");
        }
    }

    private static UpstreamUnavailableException FailureForStatus(string operation, HttpStatusCode statusCode)
    {
        var kind = statusCode switch
        {
            HttpStatusCode.TooManyRequests => UpstreamFailureKind.RateLimited,
            >= HttpStatusCode.InternalServerError => UpstreamFailureKind.BadGateway,
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => UpstreamFailureKind.AccessDenied,
            HttpStatusCode.RequestTimeout => UpstreamFailureKind.Unavailable,
            _ => UpstreamFailureKind.Rejected
        };

        return new UpstreamUnavailableException(
            $"{operation} failed with HTTP {(int)statusCode}.",
            kind);
    }

    private HttpRequestMessage CreateRequest(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (correlationContext.Current is { Length: > 0 } correlationId)
        {
            request.Headers.TryAddWithoutValidation("X-Correlation-ID", correlationId);
        }

        return request;
    }

    private sealed class SearchEnvelope
    {
        public List<UpstreamRecord>? Items { get; init; }
    }
}
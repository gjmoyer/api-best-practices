using Gateway.Core.Audit;
using Gateway.Core.Ports;

namespace Gateway.Api.Audit;

public sealed class AuditRecorder(
    IAuditWriter writer,
    IHttpContextAccessor httpContextAccessor,
    ICorrelationContext correlationContext,
    ILogger<AuditRecorder> logger)
{
    public async Task WriteAsync(
        string clientId,
        string? personId,
        string outcome,
        int statusCode,
        int? staleAgeSeconds = null)
    {
        var httpContext = httpContextAccessor.HttpContext
            ?? throw new InvalidOperationException("No HTTP context is available for audit.");

        var entry = CreateEntry(httpContext, clientId, personId, outcome, statusCode, staleAgeSeconds);
        await writer.WriteAsync([entry], CancellationToken.None);
    }

    public async Task WriteManyAsync(
        string clientId,
        IEnumerable<string?> personIds,
        string outcome,
        int statusCode,
        int? staleAgeSeconds = null)
    {
        var httpContext = httpContextAccessor.HttpContext
            ?? throw new InvalidOperationException("No HTTP context is available for audit.");

        var entries = personIds
            .Select(personId => CreateEntry(httpContext, clientId, personId, outcome, statusCode, staleAgeSeconds))
            .ToArray();

        await writer.WriteAsync(entries, CancellationToken.None);
    }

    public async Task TryWriteAsync(
        string clientId,
        string? personId,
        string outcome,
        int statusCode,
        int? staleAgeSeconds = null)
    {
        try
        {
            await WriteAsync(clientId, personId, outcome, statusCode, staleAgeSeconds);
        }
        catch (Exception exception)
        {
            logger.LogCritical(
                exception,
                "Audit failure while denying or recording a failure. Access outcome: {Outcome}, person: {PersonId}",
                outcome,
                personId);
        }
    }

    private AuditEntry CreateEntry(
        HttpContext httpContext,
        string clientId,
        string? personId,
        string outcome,
        int statusCode,
        int? staleAgeSeconds) =>
        new(
            clientId,
            personId,
            httpContext.Request.Path,
            httpContext.Request.Method,
            outcome,
            statusCode,
            correlationContext.Current ?? httpContext.TraceIdentifier,
            staleAgeSeconds);
}
namespace Gateway.Core.Audit;

public sealed record AuditEntry(
    string ClientId,
    string? PersonId,
    string Endpoint,
    string Method,
    string Outcome,
    int StatusCode,
    string CorrelationId,
    int? StaleAgeSeconds = null);
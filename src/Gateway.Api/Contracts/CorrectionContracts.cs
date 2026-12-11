namespace Gateway.Api.Contracts;

public sealed record CorrectionRequest(string Reason);

public sealed record CorrectionStatusResponse(
    string RequestId,
    string PersonId,
    string Status,
    DateTimeOffset CreatedAt);
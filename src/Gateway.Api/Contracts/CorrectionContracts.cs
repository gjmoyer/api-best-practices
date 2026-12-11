namespace Gateway.Api.Contracts;

public sealed record CorrectionRequest(string Reason);

public sealed record CorrectionResponse(string RequestId);
namespace Gateway.Core.Corrections;

public sealed record CorrectionSubmission(
    string ClientId,
    string ConsumerPersonId,
    string Reason,
    string IdempotencyKey,
    string RequestHash,
    string CorrelationId,
    string OperationName,
    string RequestPath);

public sealed record CorrectionCreationResult(
    bool Replayed,
    string RequestId,
    string ResponseJson);
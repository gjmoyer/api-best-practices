namespace Gateway.Core.Corrections;

public sealed record CorrectionRecord(
    string RequestId,
    string ConsumerPersonId,
    string ClientId,
    string Status,
    DateTimeOffset CreatedAt);
using System.ComponentModel.DataAnnotations;

namespace Gateway.Api.Contracts;

public sealed record CorrectionRequest(
    [property: StringLength(CorrectionRequest.MaxReasonLength, MinimumLength = CorrectionRequest.MinReasonLength)]
    string Reason)
{
    public const int MinReasonLength = 10;
    public const int MaxReasonLength = 2000;
}

public sealed record CorrectionStatusResponse(
    string RequestId,
    string PersonId,
    string Status,
    DateTimeOffset CreatedAt);
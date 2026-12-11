namespace Gateway.Core.Upstream;

public enum UpstreamFailureKind
{
    Unavailable,
    BadGateway,
    RateLimited
}

public sealed class UpstreamUnavailableException(
    string message,
    UpstreamFailureKind kind = UpstreamFailureKind.Unavailable,
    Exception? innerException = null)
    : Exception(message, innerException)
{
    public UpstreamFailureKind Kind { get; } = kind;
}
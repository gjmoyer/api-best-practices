namespace Gateway.Infrastructure.Options;

public sealed class UpstreamOptions
{
    public const string SectionName = "Upstream";

    public string BaseUrl { get; init; } = string.Empty;
    public string ClientCertificatePath { get; init; } = string.Empty;
    public string ClientKeyPath { get; init; } = string.Empty;
    public string CaCertificatePath { get; init; } = string.Empty;
    public int TimeoutSeconds { get; init; } = 5;
}
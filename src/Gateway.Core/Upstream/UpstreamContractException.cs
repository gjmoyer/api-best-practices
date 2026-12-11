namespace Gateway.Core.Upstream;

public sealed class UpstreamContractException(string message) : Exception(message);
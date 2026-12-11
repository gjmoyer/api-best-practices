namespace Gateway.Core.Ports;

using Gateway.Core.Corrections;

public interface ICorrectionReader
{
    Task<CorrectionRecord?> GetAsync(string requestId, string clientId, CancellationToken cancellationToken);
}
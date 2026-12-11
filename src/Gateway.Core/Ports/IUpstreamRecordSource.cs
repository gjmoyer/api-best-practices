using Gateway.Core.Upstream;

namespace Gateway.Core.Ports;

public interface IUpstreamRecordSource
{
    Task<UpstreamRecord?> GetRecordAsync(string upstreamPersonId, CancellationToken cancellationToken);

    Task<IReadOnlyList<UpstreamRecord>> SearchAsync(string query, CancellationToken cancellationToken);
}
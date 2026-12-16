namespace Gateway.Core.Ports;

using Gateway.Core.Models;

public interface IPersonCache
{
    Task<CachedPersonData?> GetAsync(string consumerPersonId, CancellationToken cancellationToken);

    Task SetAsync(string consumerPersonId, CachedPersonData data, CancellationToken cancellationToken);

    Task RemoveAsync(string consumerPersonId, CancellationToken cancellationToken);
}
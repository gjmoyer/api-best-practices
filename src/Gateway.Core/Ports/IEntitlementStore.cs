namespace Gateway.Core.Ports;

public interface IEntitlementStore
{
    Task<bool> IsEntitledAsync(string clientId, string consumerPersonId, CancellationToken cancellationToken);

    Task<IReadOnlySet<string>> GetEntitledPersonIdsAsync(string clientId, CancellationToken cancellationToken);
}
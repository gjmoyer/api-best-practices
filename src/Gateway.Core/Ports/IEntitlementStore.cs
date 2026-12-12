namespace Gateway.Core.Ports;

public interface IEntitlementStore
{
    Task<bool> IsEntitledAsync(string clientId, string consumerPersonId, CancellationToken cancellationToken);

    Task<bool> HasAnyEntitlementAsync(string clientId, CancellationToken cancellationToken);

    Task<IReadOnlySet<string>> GetEntitledConsumerIdsAsync(
        string clientId,
        IReadOnlyCollection<string> consumerPersonIds,
        CancellationToken cancellationToken);
}
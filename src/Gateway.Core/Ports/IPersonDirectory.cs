namespace Gateway.Core.Ports;

public interface IPersonDirectory
{
    Task<string?> GetUpstreamIdAsync(string consumerPersonId, CancellationToken cancellationToken);

    Task<string?> GetConsumerIdAsync(string upstreamPersonId, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<string, string>> GetConsumerIdsAsync(
        IReadOnlyCollection<string> upstreamPersonIds,
        CancellationToken cancellationToken);
}
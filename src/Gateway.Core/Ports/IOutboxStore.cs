namespace Gateway.Core.Ports;

public interface IOutboxStore
{
    Task<IReadOnlyList<OutboxMessage>> GetPendingOutboxAsync(
        int batchSize,
        CancellationToken cancellationToken);

    Task MarkOutboxSentAsync(string id, CancellationToken cancellationToken);

    Task MarkOutboxFailedAsync(
        string id,
        string error,
        int attempts,
        CancellationToken cancellationToken);
}

// Attempts is long because SQLite surfaces INTEGER columns as Int64 and
// Dapper materializes this positional record by exact constructor signature.
public sealed record OutboxMessage(
    string Id,
    string EventType,
    string Payload,
    string CorrelationId,
    long Attempts);
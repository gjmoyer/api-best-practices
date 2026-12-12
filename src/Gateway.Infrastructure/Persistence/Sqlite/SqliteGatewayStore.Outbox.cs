using System.Globalization;

using Dapper;

using Gateway.Core.Ports;

namespace Gateway.Infrastructure.Persistence.Sqlite;

public partial class SqliteGatewayStore
{
    public async Task<IReadOnlyList<OutboxMessage>> GetPendingOutboxAsync(
        int batchSize,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var now = Timestamp();
        var rows = await connection.QueryAsync<OutboxMessage>(
            """
            SELECT id AS Id, event_type AS EventType, payload AS Payload, correlation_id AS CorrelationId, attempts AS Attempts
            FROM outbox_messages
            WHERE sent_at IS NULL
              AND (next_attempt_at IS NULL OR next_attempt_at <= @Now)
            ORDER BY created_at
            LIMIT @BatchSize
            """,
            new { Now = now, BatchSize = batchSize });

        return rows.ToArray();
    }

    public async Task MarkOutboxSentAsync(string id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(
            "UPDATE outbox_messages SET sent_at = @SentAt, last_error = NULL, next_attempt_at = NULL WHERE id = @Id",
            new { Id = id, SentAt = Timestamp() });
    }

    public async Task MarkOutboxFailedAsync(
        string id,
        string error,
        int attempts,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var delaySeconds = Math.Min(300, Math.Pow(2, Math.Max(1, attempts + 1)));
        await connection.ExecuteAsync(
            """
            UPDATE outbox_messages
            SET attempts = attempts + 1,
                last_error = @Error,
                next_attempt_at = @NextAttemptAt
            WHERE id = @Id
            """,
            new
            {
                Id = id,
                Error = error,
                NextAttemptAt = _timeProvider.GetUtcNow().AddSeconds(delaySeconds).ToString("O", CultureInfo.InvariantCulture)
            });
    }
}
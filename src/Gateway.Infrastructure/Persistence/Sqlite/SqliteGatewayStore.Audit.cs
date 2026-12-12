using System.Text.Json;

using Dapper;

using Gateway.Core.Audit;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Gateway.Infrastructure.Persistence.Sqlite;

public partial class SqliteGatewayStore
{
    public async Task WriteAsync(IReadOnlyList<AuditEntry> entries, CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return;
        }

        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            var now = Timestamp();

            foreach (var entry in entries)
            {
                await InsertAuditAsync(connection, transaction, entry, now);
                await InsertOutboxAsync(
                    connection,
                    transaction,
                    "audit",
                    JsonSerializer.Serialize(entry, JsonOptions),
                    entry.CorrelationId,
                    now);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Audit write failed; the request must not proceed.");
            throw new AuditUnavailableException("The audit store is unavailable.", exception);
        }
    }

    private static async Task InsertAuditAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction transaction,
        AuditEntry entry,
        string now)
    {
        await connection.ExecuteAsync(
            """
            INSERT INTO audit_log
                (id, occurred_at, client_id, person_id, endpoint, method, outcome, status_code, correlation_id, stale_age_seconds, created_at)
            VALUES
                (@Id, @OccurredAt, @ClientId, @PersonId, @Endpoint, @Method, @Outcome, @StatusCode, @CorrelationId, @StaleAgeSeconds, @OccurredAt)
            """,
            new
            {
                Id = Guid.NewGuid().ToString("N"),
                OccurredAt = now,
                entry.ClientId,
                entry.PersonId,
                entry.Endpoint,
                entry.Method,
                entry.Outcome,
                entry.StatusCode,
                entry.CorrelationId,
                entry.StaleAgeSeconds
            },
            transaction);
    }

    private static async Task InsertOutboxAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction transaction,
        string eventType,
        string payload,
        string correlationId,
        string now)
    {
        await connection.ExecuteAsync(
            """
            INSERT INTO outbox_messages (id, event_type, payload, correlation_id, created_at)
            VALUES (@Id, @EventType, @Payload, @CorrelationId, @CreatedAt)
            """,
            new
            {
                Id = Guid.NewGuid().ToString("N"),
                EventType = eventType,
                Payload = payload,
                CorrelationId = correlationId,
                CreatedAt = now
            },
            transaction);
    }
}
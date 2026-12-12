using System.Data;
using System.Globalization;
using System.Text.Json;

using Dapper;

using Gateway.Core.Audit;
using Gateway.Core.Corrections;
using Gateway.Core.Ports;

using Microsoft.Extensions.Logging;

namespace Gateway.Infrastructure.Persistence.Sqlite;

public partial class SqliteGatewayStore
{
    public async Task<CorrectionCreationResult> CreateAsync(
        CorrectionSubmission submission,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);

            // BEGIN IMMEDIATE serializes writers inside SQLite. The composite idempotency
            // key plus a unique constraint is the real concurrency guard; it is a database
            // constraint, not a process-local lock, so it survives a future Azure SQL provider.
            await using var transaction = connection.BeginTransaction(IsolationLevel.Serializable, deferred: false);
            var now = _timeProvider.GetUtcNow();
            var nowText = now.ToString("O", CultureInfo.InvariantCulture);
            var expiresAt = now.AddHours(24).ToString("O", CultureInfo.InvariantCulture);

            var existing = await connection.QuerySingleOrDefaultAsync<IdempotencyRow>(
                """
                SELECT request_hash AS RequestHash, status_code AS StatusCode, response_body AS ResponseBody, expires_at AS ExpiresAt
                FROM idempotency_keys
                WHERE client_id = @ClientId AND endpoint = @Endpoint AND consumer_person_id = @ConsumerPersonId AND key = @Key
                """,
                new
                {
                    submission.ClientId,
                    submission.Endpoint,
                    submission.ConsumerPersonId,
                    Key = submission.IdempotencyKey
                },
                transaction);

            if (existing is not null)
            {
                var expired = DateTimeOffset.TryParse(existing.ExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var expiry) && expiry <= now;
                if (!expired)
                {
                    if (!string.Equals(existing.RequestHash, submission.RequestHash, StringComparison.Ordinal))
                    {
                        throw new IdempotencyConflictException();
                    }

                    if (string.IsNullOrWhiteSpace(existing.ResponseBody))
                    {
                        throw new IdempotencyInProgressException();
                    }

                    await InsertAuditAsync(
                        connection,
                        transaction,
                        CreateAuditEntry(submission, "replayed", 201),
                        nowText);
                    await InsertOutboxAsync(
                        connection,
                        transaction,
                        "audit",
                        JsonSerializer.Serialize(CreateAuditEntry(submission, "replayed", 201), JsonOptions),
                        submission.CorrelationId,
                        nowText);
                    await transaction.CommitAsync(cancellationToken);

                    var replayId = JsonSerializer.Deserialize<CorrectionResponse>(existing.ResponseBody, JsonOptions)?.RequestId
                        ?? throw new InvalidOperationException("Stored idempotent response is invalid.");
                    return new CorrectionCreationResult(true, replayId, existing.ResponseBody);
                }

                await connection.ExecuteAsync(
                    "DELETE FROM idempotency_keys WHERE client_id = @ClientId AND endpoint = @Endpoint AND consumer_person_id = @ConsumerPersonId AND key = @Key",
                    new { submission.ClientId, submission.Endpoint, submission.ConsumerPersonId, Key = submission.IdempotencyKey },
                    transaction);
            }

            var requestId = Guid.NewGuid().ToString("N");
            var responseJson = JsonSerializer.Serialize(
                new CorrectionResponse(requestId, submission.ConsumerPersonId, "submitted", now),
                JsonOptions);
            var auditEntry = CreateAuditEntry(submission, "created", 201);

            await connection.ExecuteAsync(
                """
                INSERT INTO correction_requests
                    (id, consumer_person_id, client_id, reason, correlation_id, created_at, status)
                VALUES
                    (@Id, @ConsumerPersonId, @ClientId, @Reason, @CorrelationId, @CreatedAt, 'submitted')
                """,
                new
                {
                    Id = requestId,
                    submission.ConsumerPersonId,
                    submission.ClientId,
                    submission.Reason,
                    submission.CorrelationId,
                    CreatedAt = nowText
                },
                transaction);

            await InsertAuditAsync(connection, transaction, auditEntry, nowText);
            await InsertOutboxAsync(
                connection,
                transaction,
                "audit",
                JsonSerializer.Serialize(auditEntry, JsonOptions),
                submission.CorrelationId,
                nowText);
            await InsertOutboxAsync(
                connection,
                transaction,
                "correction_requested",
                JsonSerializer.Serialize(new CorrectionOutboxPayload(requestId, submission.ConsumerPersonId, submission.ClientId), JsonOptions),
                submission.CorrelationId,
                nowText);

            await connection.ExecuteAsync(
                """
                INSERT INTO idempotency_keys
                    (client_id, endpoint, consumer_person_id, key, request_hash, status_code, response_body, created_at, expires_at)
                VALUES
                    (@ClientId, @Endpoint, @ConsumerPersonId, @Key, @RequestHash, @StatusCode, @ResponseBody, @CreatedAt, @ExpiresAt)
                """,
                new
                {
                    submission.ClientId,
                    submission.Endpoint,
                    submission.ConsumerPersonId,
                    Key = submission.IdempotencyKey,
                    submission.RequestHash,
                    StatusCode = 201,
                    ResponseBody = responseJson,
                    CreatedAt = nowText,
                    ExpiresAt = expiresAt
                },
                transaction);

            await transaction.CommitAsync(cancellationToken);
            return new CorrectionCreationResult(false, requestId, responseJson);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not IdempotencyConflictException and not IdempotencyInProgressException)
        {
            _logger.LogError(exception, "Correction request transaction failed.");
            throw new AuditUnavailableException("The correction request could not be persisted.", exception);
        }
    }

    public async Task<CorrectionRecord?> GetAsync(
        string requestId,
        string clientId,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<CorrectionRow>(
            """
            SELECT id AS RequestId, consumer_person_id AS ConsumerPersonId, client_id AS ClientId,
                   status AS Status, created_at AS CreatedAt
            FROM correction_requests
            WHERE id = @RequestId AND client_id = @ClientId
            """,
            new { RequestId = requestId, ClientId = clientId });

        if (row is null)
        {
            return null;
        }

        return new CorrectionRecord(
            row.RequestId,
            row.ConsumerPersonId,
            row.ClientId,
            row.Status,
            DateTimeOffset.Parse(row.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }

    private static AuditEntry CreateAuditEntry(CorrectionSubmission submission, string outcome, int statusCode) =>
        new(
            submission.ClientId,
            submission.ConsumerPersonId,
            submission.Endpoint,
            "POST",
            outcome,
            statusCode,
            submission.CorrelationId);

    private sealed class IdempotencyRow
    {
        public required string RequestHash { get; set; }
        public int StatusCode { get; set; }
        public string? ResponseBody { get; set; }
        public required string ExpiresAt { get; set; }
    }

    private sealed record CorrectionResponse(
        string RequestId,
        string PersonId,
        string Status,
        DateTimeOffset CreatedAt);

    private sealed record CorrectionOutboxPayload(string CorrectionRequestId, string PersonId, string ClientId);

    private sealed class CorrectionRow
    {
        public required string RequestId { get; set; }
        public required string ConsumerPersonId { get; set; }
        public required string ClientId { get; set; }
        public required string Status { get; set; }
        public required string CreatedAt { get; set; }
    }
}
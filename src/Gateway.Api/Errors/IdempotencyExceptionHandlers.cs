using Gateway.Api.Audit;
using Gateway.Api.Auth;
using Gateway.Core.Corrections;

using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Gateway.Api.Errors;

public sealed class IdempotencyConflictExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<IdempotencyConflictExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not IdempotencyConflictException)
        {
            return false;
        }

        // Best-effort audit, like other denied outcomes: reusing a key with a
        // different body is worth recording even though creation/replay audit
        // rows are written transactionally by the store.
        logger.LogWarning("Idempotency key reused with a different request body.");
        await TryAuditAsync(httpContext, "idempotency_conflict");

        httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Idempotency conflict",
                Detail = "The idempotency key was already used with a different request body.",
                Instance = httpContext.Request.Path,
                Extensions = { ["code"] = "idempotency_key_conflict" }
            }
        });

        return true;
    }

    private static async Task TryAuditAsync(HttpContext httpContext, string outcome)
    {
        var clientId = ScopeClaims.GetClientId(httpContext.User);
        if (clientId is null)
        {
            return;
        }

        var personId = PersonIdFromRequest.Get(httpContext);
        var recorder = httpContext.RequestServices.GetService<AuditRecorder>();
        if (recorder is not null)
        {
            await recorder.TryWriteAsync(clientId, personId, outcome, StatusCodes.Status409Conflict);
        }
    }
}

// Reserved for a future two-phase store provider. The SQLite provider takes
// BEGIN IMMEDIATE, so a concurrent duplicate waits and then replays instead of
// reaching this state; see ADR 0003 / README "Persistence".
public sealed class IdempotencyInProgressExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<IdempotencyInProgressExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not IdempotencyInProgressException)
        {
            return false;
        }

        logger.LogWarning("Idempotent request already in progress.");
        await TryAuditAsync(httpContext, "idempotency_in_progress");

        httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
        httpContext.Response.Headers.RetryAfter = "1";
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Request in progress",
                Detail = "A request with this idempotency key is already in progress.",
                Instance = httpContext.Request.Path,
                Extensions = { ["code"] = "idempotency_in_progress" }
            }
        });

        return true;
    }

    private static async Task TryAuditAsync(HttpContext httpContext, string outcome)
    {
        var clientId = ScopeClaims.GetClientId(httpContext.User);
        if (clientId is null)
        {
            return;
        }

        var personId = PersonIdFromRequest.Get(httpContext);
        var recorder = httpContext.RequestServices.GetService<AuditRecorder>();
        if (recorder is not null)
        {
            await recorder.TryWriteAsync(clientId, personId, outcome, StatusCodes.Status409Conflict);
        }
    }
}
using Gateway.Api.Audit;
using Gateway.Api.Auth;
using Gateway.Core.Upstream;

using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Gateway.Api.Errors;

public sealed class UpstreamUnavailableExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<UpstreamUnavailableExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not UpstreamUnavailableException upstreamException)
        {
            return false;
        }

        var (status, code, title, detail, retryAfter) = upstreamException.Kind switch
        {
            UpstreamFailureKind.BadGateway or UpstreamFailureKind.AccessDenied => (
                StatusCodes.Status502BadGateway,
                "upstream_bad_gateway",
                "Upstream bad gateway",
                "The upstream service returned an invalid response.",
                (string?)null),
            UpstreamFailureKind.RateLimited => (
                StatusCodes.Status503ServiceUnavailable,
                "upstream_rate_limited",
                "Upstream rate limited",
                "The upstream service is rate limiting requests.",
                "1"),
            _ => (
                StatusCodes.Status503ServiceUnavailable,
                "upstream_unavailable",
                "Upstream unavailable",
                "The upstream service is unavailable.",
                (string?)null)
        };

        logger.LogWarning(exception, "Upstream request failed with kind {Kind}.", upstreamException.Kind);
        await TryAuditAsync(httpContext, "upstream_error", status);

        httpContext.Response.StatusCode = status;
        if (retryAfter is not null)
        {
            httpContext.Response.Headers.RetryAfter = retryAfter;
        }

        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = detail,
                Instance = httpContext.Request.Path,
                Extensions = { ["code"] = code }
            }
        });

        return true;
    }

    private static async Task TryAuditAsync(HttpContext httpContext, string outcome, int status)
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
            await recorder.TryWriteAsync(clientId, personId, outcome, status);
        }
    }
}

public sealed class UpstreamContractExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<UpstreamContractExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not UpstreamContractException)
        {
            return false;
        }

        logger.LogError(exception, "Upstream contract violation.");
        await TryAuditAsync(httpContext);

        httpContext.Response.StatusCode = StatusCodes.Status502BadGateway;
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status502BadGateway,
                Title = "Upstream contract violation",
                Detail = "The upstream service returned an invalid response.",
                Instance = httpContext.Request.Path,
                Extensions = { ["code"] = "upstream_contract_violation" }
            }
        });

        return true;
    }

    private static async Task TryAuditAsync(HttpContext httpContext)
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
            await recorder.TryWriteAsync(clientId, personId, "contract_error", StatusCodes.Status502BadGateway);
        }
    }
}

public sealed class BadHttpRequestExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<BadHttpRequestExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not BadHttpRequestException badRequest)
        {
            return false;
        }

        if (httpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogDebug("Client disconnected while the request was being read.");
            httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            return true;
        }

        var status = badRequest.StatusCode == 0
            ? StatusCodes.Status400BadRequest
            : badRequest.StatusCode;
        var (title, detail, code) = ProblemDetailsDescriptor.ForStatus(status);

        logger.LogInformation("Rejected malformed request with status {StatusCode}.", status);

        httpContext.Response.StatusCode = status;
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = detail,
                Instance = httpContext.Request.Path,
                Extensions = { ["code"] = code }
            }
        });

        return true;
    }
}

public sealed class UnhandledExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<UnhandledExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            // Client disconnected mid-request (e.g. during an upstream call);
            // there is nobody left to read a Problem Details body.
            logger.LogDebug("Client disconnected; request cancelled.");
            httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            return true;
        }

        logger.LogError(exception, "Unhandled exception.");
        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "Internal server error",
                Detail = "An unexpected error occurred.",
                Instance = httpContext.Request.Path,
                Extensions = { ["code"] = "internal_error" }
            }
        });

        return true;
    }
}
using Gateway.Core.Audit;

using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Gateway.Api.Errors;

public sealed class AuditUnavailableExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<AuditUnavailableExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not AuditUnavailableException)
        {
            return false;
        }

        logger.LogCritical(exception, "Audit store unavailable; refusing to serve or persist the request.");
        httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "Audit unavailable",
                Detail = "The audit store is unavailable; the request was refused.",
                Instance = httpContext.Request.Path,
                Extensions = { ["code"] = "audit_unavailable" }
            }
        });

        return true;
    }
}
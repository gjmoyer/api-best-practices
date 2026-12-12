using Gateway.Api.Audit;
using Gateway.Api.Errors;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;

namespace Gateway.Api.Auth;

public static class JwtBearerProblemEvents
{
    public static async Task OnChallenge(JwtBearerChallengeContext context)
    {
        context.HandleResponse();
        context.Response.Headers.WWWAuthenticate = "Bearer";
        await WriteAsync(context.HttpContext, StatusCodes.Status401Unauthorized, "Unauthorized",
            "A valid bearer token is required.", "authentication_required");
    }

    public static async Task OnForbidden(ForbiddenContext context)
    {
        await TryAuditDeniedAsync(context.HttpContext);
        await WriteAsync(context.HttpContext, StatusCodes.Status403Forbidden, "Forbidden",
            "The caller lacks the required scope.", "insufficient_scope");
    }

    private static async Task TryAuditDeniedAsync(HttpContext httpContext)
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
            await recorder.TryWriteAsync(clientId, personId, "denied", StatusCodes.Status403Forbidden);
        }
    }

    private static async Task WriteAsync(
        HttpContext httpContext,
        int status,
        string title,
        string detail,
        string code)
    {
        httpContext.Response.StatusCode = status;
        var problemDetails = httpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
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
    }
}
namespace Gateway.Api.Errors;

/// <summary>
/// Extracts the consumer person ID for best-effort audit rows written from
/// auth events and exception handlers. Route values are not reliably
/// available by the time the exception-handler middleware runs (they can be
/// cleared along with the response), so fall back to the URL segment after
/// "persons" in paths like /v1/persons/{personId}/correction-requests.
/// </summary>
internal static class PersonIdFromRequest
{
    public static string? Get(HttpContext httpContext)
    {
        if (httpContext.Request.RouteValues["personId"]?.ToString() is { Length: > 0 } routeValue)
        {
            return routeValue;
        }

        var segments = httpContext.Request.Path.Value?
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments is null)
        {
            return null;
        }

        for (var index = 0; index + 1 < segments.Length; index++)
        {
            if (string.Equals(segments[index], "persons", StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(segments[index + 1]);
            }
        }

        return null;
    }
}
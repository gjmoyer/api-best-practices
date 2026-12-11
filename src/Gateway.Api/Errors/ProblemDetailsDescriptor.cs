namespace Gateway.Api.Errors;

internal static class ProblemDetailsDescriptor
{
    public static (string Title, string Detail, string Code) ForStatus(int statusCode) =>
        statusCode switch
        {
            StatusCodes.Status400BadRequest => (
                "Bad Request",
                "The request is invalid.",
                "bad_request"),
            StatusCodes.Status401Unauthorized => (
                "Unauthorized",
                "Authentication is required.",
                "authentication_required"),
            StatusCodes.Status403Forbidden => (
                "Forbidden",
                "The caller is not permitted to perform this action.",
                "forbidden"),
            StatusCodes.Status404NotFound => (
                "Not Found",
                "The requested resource was not found.",
                "not_found"),
            StatusCodes.Status405MethodNotAllowed => (
                "Method Not Allowed",
                "The HTTP method is not allowed for this resource.",
                "method_not_allowed"),
            StatusCodes.Status408RequestTimeout => (
                "Request Timeout",
                "The request timed out.",
                "request_timeout"),
            StatusCodes.Status409Conflict => (
                "Conflict",
                "The request conflicts with the current state.",
                "conflict"),
            StatusCodes.Status413PayloadTooLarge => (
                "Payload Too Large",
                "The request body is too large.",
                "payload_too_large"),
            StatusCodes.Status415UnsupportedMediaType => (
                "Unsupported Media Type",
                "The request media type is not supported.",
                "unsupported_media_type"),
            StatusCodes.Status429TooManyRequests => (
                "Too Many Requests",
                "The client rate limit was exceeded.",
                "rate_limited"),
            StatusCodes.Status500InternalServerError => (
                "Internal Server Error",
                "An unexpected error occurred.",
                "internal_error"),
            StatusCodes.Status502BadGateway => (
                "Bad Gateway",
                "The upstream service returned an invalid response.",
                "upstream_bad_gateway"),
            StatusCodes.Status503ServiceUnavailable => (
                "Service Unavailable",
                "The service is temporarily unavailable.",
                "service_unavailable"),
            _ => (
                "Request Failed",
                "The request could not be completed.",
                "request_failed")
        };
}
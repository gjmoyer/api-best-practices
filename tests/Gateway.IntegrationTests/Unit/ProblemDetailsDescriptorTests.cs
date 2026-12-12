using Gateway.Api.Errors;

namespace Gateway.IntegrationTests.Unit;

[TestClass]
public sealed class ProblemDetailsDescriptorTests
{
    [TestMethod]
    [DataRow(400, "Bad Request", "The request is invalid.", "bad_request")]
    [DataRow(401, "Unauthorized", "Authentication is required.", "authentication_required")]
    [DataRow(403, "Forbidden", "The caller is not permitted to perform this action.", "forbidden")]
    [DataRow(404, "Not Found", "The requested resource was not found.", "not_found")]
    [DataRow(405, "Method Not Allowed", "The HTTP method is not allowed for this resource.", "method_not_allowed")]
    [DataRow(408, "Request Timeout", "The request timed out.", "request_timeout")]
    [DataRow(409, "Conflict", "The request conflicts with the current state.", "conflict")]
    [DataRow(413, "Payload Too Large", "The request body is too large.", "payload_too_large")]
    [DataRow(415, "Unsupported Media Type", "The request media type is not supported.", "unsupported_media_type")]
    [DataRow(429, "Too Many Requests", "The client rate limit was exceeded.", "rate_limited")]
    [DataRow(500, "Internal Server Error", "An unexpected error occurred.", "internal_error")]
    [DataRow(502, "Bad Gateway", "The upstream service returned an invalid response.", "upstream_bad_gateway")]
    [DataRow(503, "Service Unavailable", "The service is temporarily unavailable.", "service_unavailable")]
    [DataRow(418, "Request Failed", "The request could not be completed.", "request_failed")]
    [DataRow(204, "Request Failed", "The request could not be completed.", "request_failed")]
    public void ForStatus_MapsEveryKnownStatusAndDefaultsOthers(
        int status, string expectedTitle, string expectedDetail, string expectedCode)
    {
        var (title, detail, code) = ProblemDetailsDescriptor.ForStatus(status);

        Assert.AreEqual(expectedTitle, title);
        Assert.AreEqual(expectedDetail, detail);
        Assert.AreEqual(expectedCode, code);
    }
}
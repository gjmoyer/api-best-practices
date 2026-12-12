using Gateway.Api.Middleware;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gateway.IntegrationTests.Unit;

[TestClass]
public sealed class CorrelationIdMiddlewareTests
{
    [TestMethod]
    public async Task InvokeAsync_ValidHeader_IsPreservedEverywhere()
    {
        var context = new CorrelationContext();
        var middleware = CreateMiddleware(context, out var captured);
        var httpContext = CreateContext("abc-123_XYZ:42");

        await middleware.InvokeAsync(httpContext);

        Assert.AreEqual("abc-123_XYZ:42", httpContext.Response.Headers[CorrelationIdMiddleware.HeaderName].ToString());
        Assert.AreEqual("abc-123_XYZ:42", httpContext.Items[CorrelationIdMiddleware.ItemKey]);
        Assert.AreEqual("abc-123_XYZ:42", httpContext.TraceIdentifier);
        Assert.AreEqual("abc-123_XYZ:42", captured.Value);
    }

    [TestMethod]
    public async Task InvokeAsync_MissingHeader_GeneratesNewId()
    {
        var context = new CorrelationContext();
        var middleware = CreateMiddleware(context, out var captured);
        var httpContext = CreateContext(null);

        await middleware.InvokeAsync(httpContext);

        Assert.AreEqual(32, captured.Value?.Length);
        Assert.AreEqual(captured.Value, httpContext.Response.Headers[CorrelationIdMiddleware.HeaderName].ToString());
        Assert.AreEqual(captured.Value, httpContext.TraceIdentifier);
    }

    [TestMethod]
    public async Task InvokeAsync_InvalidCharacters_GenerateNewId()
    {
        var context = new CorrelationContext();
        var middleware = CreateMiddleware(context, out var captured);
        var httpContext = CreateContext("bad id!");

        await middleware.InvokeAsync(httpContext);

        Assert.AreNotEqual("bad id!", captured.Value);
        Assert.AreEqual(32, captured.Value?.Length);
    }

    [TestMethod]
    public async Task InvokeAsync_OversizedHeader_GeneratesNewId()
    {
        var context = new CorrelationContext();
        var middleware = CreateMiddleware(context, out var captured);
        var httpContext = CreateContext(new string('a', 129));

        await middleware.InvokeAsync(httpContext);

        Assert.AreEqual(32, captured.Value?.Length);
    }

    private static CorrelationIdMiddleware CreateMiddleware(
        CorrelationContext context,
        out CapturedCorrelation captured)
    {
        var holder = new CapturedCorrelation();
        captured = holder;
        RequestDelegate next = _ =>
        {
            holder.Value = context.Current;
            return Task.CompletedTask;
        };
        return new CorrelationIdMiddleware(
            next,
            context,
            NullLogger<CorrelationIdMiddleware>.Instance);
    }

    private static DefaultHttpContext CreateContext(string? correlationId)
    {
        var httpContext = new DefaultHttpContext
        {
            Response = { Body = new MemoryStream() }
        };
        if (correlationId is not null)
        {
            httpContext.Request.Headers[CorrelationIdMiddleware.HeaderName] = correlationId;
        }

        return httpContext;
    }

    private sealed class CapturedCorrelation
    {
        public string? Value { get; set; }
    }
}
using System.Text.Json;

using Gateway.Api.Health;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Gateway.IntegrationTests.Unit;

[TestClass]
public sealed class HealthResponseWriterTests
{
    [TestMethod]
    public async Task WriteAsync_Production_ReturnsOnlyOverallStatus()
    {
        var httpContext = CreateContext("Production");

        await HealthResponseWriter.WriteAsync(httpContext, CreateReport());

        using var document = JsonDocument.Parse(ReadBody(httpContext));
        Assert.AreEqual("Healthy", document.RootElement.GetProperty("status").GetString());
        Assert.IsFalse(document.RootElement.TryGetProperty("checks", out _));
    }

    [TestMethod]
    [DataRow("Development")]
    [DataRow("Testing")]
    public async Task WriteAsync_DevelopmentAndTesting_IncludesCheckDetails(string environmentName)
    {
        var httpContext = CreateContext(environmentName);

        await HealthResponseWriter.WriteAsync(httpContext, CreateReport());

        using var document = JsonDocument.Parse(ReadBody(httpContext));
        Assert.AreEqual("Healthy", document.RootElement.GetProperty("status").GetString());
        var checks = document.RootElement.GetProperty("checks");
        Assert.AreEqual(1, checks.GetArrayLength());
        Assert.AreEqual("store", checks[0].GetProperty("name").GetString());
        Assert.AreEqual("Healthy", checks[0].GetProperty("status").GetString());
    }

    private static HealthReport CreateReport() =>
        new(
            new Dictionary<string, HealthReportEntry>
            {
                ["store"] = new(HealthStatus.Healthy, "ok", TimeSpan.FromMilliseconds(3), null, null)
            },
            TimeSpan.FromMilliseconds(3));

    private static DefaultHttpContext CreateContext(string environmentName)
    {
        var services = new ServiceCollection()
            .AddSingleton<IHostEnvironment>(new TestEnvironment(environmentName))
            .BuildServiceProvider();
        return new DefaultHttpContext
        {
            RequestServices = services,
            Response = { Body = new MemoryStream() }
        };
    }

    private static string ReadBody(HttpContext httpContext)
    {
        httpContext.Response.Body.Position = 0;
        using var reader = new StreamReader(httpContext.Response.Body, leaveOpen: true);
        return reader.ReadToEnd();
    }

    private sealed class TestEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;

        public string ApplicationName { get; set; } = "Gateway.IntegrationTests";

        public string ContentRootPath { get; set; } = Path.GetTempPath();

        public IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
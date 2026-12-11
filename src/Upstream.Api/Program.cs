using System.Security.Cryptography.X509Certificates;

using Microsoft.AspNetCore.Server.Kestrel.Https;

using Upstream.Api.Models;
using Upstream.Api.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.UseUtcTimestamp = true;
});

var tls = builder.Configuration.GetSection("Tls").Get<TlsOptions>()
    ?? throw new InvalidOperationException("Tls configuration is required.");

var serverCertificate = UpstreamCertificateLoader.LoadFromPem(tls.ServerCertificatePath, tls.ServerKeyPath);
var caCertificate = UpstreamCertificateLoader.LoadCertificate(tls.CaCertificatePath);

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(tls.Port, listenOptions =>
    {
        listenOptions.UseHttps(https =>
        {
            https.ServerCertificate = serverCertificate;
            https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
            https.ClientCertificateValidation = (certificate, _, _) =>
                UpstreamCertificateLoader.ValidateClientCertificate(
                    certificate,
                    caCertificate,
                    tls.AllowedClientSubject,
                    tls.AllowedClientCertificateThumbprint);
        });
    });
});

builder.Services.AddSingleton<RecordStore>();
builder.Services.AddSingleton(caCertificate);

var app = builder.Build();

app.Use(async (context, next) =>
{
    var correlationId = context.Request.Headers["X-Correlation-ID"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(correlationId) || correlationId.Length > 128)
    {
        correlationId = Guid.NewGuid().ToString("N");
    }

    context.Items["CorrelationId"] = correlationId;
    context.Response.Headers["X-Correlation-ID"] = correlationId;

    using (app.Logger.BeginScope(new Dictionary<string, object?>
    {
        ["CorrelationId"] = correlationId
    }))
    {
        await next();
    }
});

app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }));

var records = app.Services.GetRequiredService<RecordStore>();

app.MapGet("/internal/records/{recordId}", (string recordId) =>
{
    var record = records.Find(recordId);
    return record is null
        ? Results.NotFound(new { message = "Record not found." })
        : Results.Ok(record);
});

app.MapGet("/internal/records", (string? name) =>
{
    var matches = records.Search(name);
    return Results.Ok(new { items = matches });
});

app.Run();

public sealed class TlsOptions
{
    public int Port { get; init; } = 8443;
    public required string ServerCertificatePath { get; init; }
    public required string ServerKeyPath { get; init; }
    public required string CaCertificatePath { get; init; }
    public string AllowedClientSubject { get; init; } = "gateway";
    public string? AllowedClientCertificateThumbprint { get; init; }
}
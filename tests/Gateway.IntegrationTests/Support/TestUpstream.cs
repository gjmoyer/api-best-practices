using System.Net;
using System.Text.Json;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Upstream.Api.Models;

namespace Gateway.IntegrationTests.Support;

public enum UpstreamScenario
{
    Normal,
    Timeout,
    Error,
    Missing,
    Forbidden,
    RateLimited,
    WrongRecord,
    MissingPeriods,
    NullPeriods,
    Partial,
    SchemaDrift
}

public sealed class TestUpstream : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly WebApplication _app;
    private readonly UpstreamRecord[] _records;

    private TestUpstream(WebApplication app, UpstreamRecord[] records, string baseUrl)
    {
        _app = app;
        _records = records;
        BaseUrl = baseUrl;
    }

    public string BaseUrl { get; private set; }
    public UpstreamScenario Scenario { get; set; }

    public static async Task<TestUpstream> StartAsync(TestCertificates certificates)
    {
        var seedPath = Path.Combine(AppContext.BaseDirectory, "seed", "upstream-persons.json");
        var seed = JsonSerializer.Deserialize<SeedDocument>(
            await File.ReadAllTextAsync(seedPath),
            JsonOptions) ?? throw new InvalidOperationException("Could not load test seed.");
        var records = seed.Records.OrderBy(record => record.RecordId, StringComparer.Ordinal).ToArray();

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0, listen =>
            {
                listen.UseHttps(https =>
                {
                    https.ServerCertificate = certificates.Server;
                    https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
                    https.ClientCertificateValidation = (certificate, _, _) =>
                        TestCertificates.ValidateClient(certificate, certificates.Ca, "gateway");
                });
            });
        });

        var app = builder.Build();
        var upstream = new TestUpstream(app, records, string.Empty);

        app.MapGet("/health/live", () => upstream.Scenario == UpstreamScenario.Error
            ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
            : Results.Ok(new { status = "ok" }));

        app.MapGet("/internal/records/{recordId}", async (string recordId, CancellationToken cancellationToken) =>
        {
            if (upstream.Scenario == UpstreamScenario.Timeout)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
                return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
            }

            if (upstream.Scenario == UpstreamScenario.Error)
            {
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }

            var record = records.FirstOrDefault(item =>
                string.Equals(item.RecordId, recordId, StringComparison.OrdinalIgnoreCase));
            if (record is null)
            {
                return Results.NotFound(new { message = "Record not found." });
            }

            return upstream.Scenario switch
            {
                UpstreamScenario.Missing => Results.NotFound(),
                UpstreamScenario.Forbidden => Results.StatusCode(StatusCodes.Status403Forbidden),
                UpstreamScenario.RateLimited => Results.StatusCode(StatusCodes.Status429TooManyRequests),
                UpstreamScenario.WrongRecord => Results.Json(records.First(other => other.RecordId != record.RecordId)),
                UpstreamScenario.MissingPeriods => Results.Json(new
                {
                    record.RecordId,
                    record.FirstName,
                    record.LastName,
                    record.DateOfBirth,
                    record.RecordStatus
                }),
                UpstreamScenario.NullPeriods => Results.Json(new
                {
                    record.RecordId,
                    record.FirstName,
                    record.LastName,
                    record.DateOfBirth,
                    record.RecordStatus,
                    servicePeriods = (object?)null
                }),
                UpstreamScenario.Partial => Results.Json(new
                {
                    recordId = record.RecordId,
                    firstName = record.FirstName,
                    lastName = record.LastName,
                    servicePeriods = Array.Empty<object>()
                }),
                UpstreamScenario.SchemaDrift => Results.Json(new UpstreamRecord
                {
                    RecordId = record.RecordId,
                    FirstName = record.FirstName,
                    MiddleName = record.MiddleName,
                    LastName = record.LastName,
                    DateOfBirth = JsonSerializer.SerializeToElement("not-a-date"),
                    ServicePeriods = record.ServicePeriods,
                    RecordStatus = record.RecordStatus
                }),
                _ => Results.Json(record)
            };
        });

        app.MapGet("/internal/records", async (string? name, CancellationToken cancellationToken) =>
        {
            if (upstream.Scenario == UpstreamScenario.Timeout)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
                return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
            }

            if (upstream.Scenario == UpstreamScenario.Error)
            {
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }

            var matches = string.IsNullOrWhiteSpace(name)
                ? records
                : records.Where(record => record.FullName.Contains(name, StringComparison.OrdinalIgnoreCase)).ToArray();

            return Results.Ok(new { items = matches });
        });

        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses;
        upstream.BaseUrl = addresses.First();
        return upstream;
    }

    public void Reset() => Scenario = UpstreamScenario.Normal;

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
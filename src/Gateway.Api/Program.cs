using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

using Gateway.Api.Audit;
using Gateway.Api.Auth;
using Gateway.Api.Endpoints;
using Gateway.Api.Errors;
using Gateway.Api.Health;
using Gateway.Api.Middleware;
using Gateway.Api.Options;
using Gateway.Core.Ports;
using Gateway.Infrastructure;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.UseUtcTimestamp = true;
});

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        if (context.HttpContext.Items[CorrelationIdMiddleware.ItemKey] is string correlationId)
        {
            context.ProblemDetails.Extensions["correlationId"] = correlationId;
        }

        if (System.Diagnostics.Activity.Current?.Id is { Length: > 0 } traceId)
        {
            context.ProblemDetails.Extensions["traceId"] = traceId;
        }
    };
});

builder.Services.AddExceptionHandler<AuditUnavailableExceptionHandler>();
builder.Services.AddExceptionHandler<UpstreamUnavailableExceptionHandler>();
builder.Services.AddExceptionHandler<UpstreamContractExceptionHandler>();
builder.Services.AddExceptionHandler<IdempotencyConflictExceptionHandler>();
builder.Services.AddExceptionHandler<IdempotencyInProgressExceptionHandler>();
builder.Services.AddExceptionHandler<BadHttpRequestExceptionHandler>();
builder.Services.AddExceptionHandler<UnhandledExceptionHandler>();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddGatewayInfrastructure(builder.Configuration);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AuditRecorder>();
builder.Services.AddSingleton<CorrelationContext>();
builder.Services.AddSingleton<ICorrelationContext>(provider => provider.GetRequiredService<CorrelationContext>());

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

// Read authentication settings when the options are resolved, not while the host is being
// constructed. This keeps configuration-test overrides (and future reloads) effective.
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IConfiguration>((options, configuration) =>
    {
        var authority = configuration["Authentication:Authority"]
            ?? throw new InvalidOperationException("Authentication:Authority is required.");
        var audience = configuration["Authentication:Audience"]
            ?? throw new InvalidOperationException("Authentication:Audience is required.");

        options.Authority = authority;
        options.Audience = audience;
        options.RequireHttpsMetadata = configuration.GetValue("Authentication:RequireHttpsMetadata", true);
        options.MapInboundClaims = false;

        var metadataAddress = configuration["Authentication:MetadataAddress"];
        if (!string.IsNullOrWhiteSpace(metadataAddress))
        {
            options.MetadataAddress = metadataAddress;
        }

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidAudience = audience,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = "preferred_username",
            RoleClaimType = "roles"
        };

        options.Events = new JwtBearerEvents
        {
            OnChallenge = JwtBearerProblemEvents.OnChallenge,
            OnForbidden = JwtBearerProblemEvents.OnForbidden
        };
    });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(ScopeClaims.RecordsReadPolicy, policy =>
        policy.RequireAuthenticatedUser()
            .RequireAssertion(context => ScopeClaims.HasRecordsRead(context.User)))
    .AddPolicy(ScopeClaims.CorrectionsWritePolicy, policy =>
        policy.RequireAuthenticatedUser()
            .RequireAssertion(context => ScopeClaims.HasCorrectionsWrite(context.User)));

static void AddBearerScheme(OpenApiDocument document)
{
    if (document.Components is null)
    {
        document.Components = new OpenApiComponents();
    }

    document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
    document.Security ??= [];
    document.Components.SecuritySchemes.Add("bearerAuth", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "OAuth 2.0 client-credentials access token. Keycloak issues tokens locally; Entra ID does when deployed."
    });
    document.Security.Add(new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("bearerAuth", document)] = []
    });
}

builder.Services.AddOpenApi("v1", options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Info.Title = "API Showcase Gateway";
    document.Info.Version = "v1";
    document.Info.Description = "Synthetic records gateway — v1 exposure contract.";
    AddBearerScheme(document);
    return Task.CompletedTask;
}));

builder.Services.AddOpenApi("v2", options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Info.Title = "API Showcase Gateway";
    document.Info.Version = "v2";
    document.Info.Description = "Synthetic records gateway — v2 groups exposures by type.";
    AddBearerScheme(document);
    return Task.CompletedTask;
}));

builder.Services.AddOptions<RateLimitingOptions>()
    .Bind(builder.Configuration.GetSection(RateLimitingOptions.SectionName))
    .Validate(options => options.PermitLimitPerMinute > 0,
        "RateLimiting:PermitLimitPerMinute must be greater than zero.")
    .ValidateOnStart();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy("per-client", httpContext =>
    {
        var partitionKey = ScopeClaims.GetClientId(httpContext.User)
            ?? httpContext.Connection.RemoteIpAddress?.ToString()
            ?? "anonymous";
        var permitLimit = httpContext.RequestServices
            .GetRequiredService<IOptions<RateLimitingOptions>>().Value.PermitLimitPerMinute;

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });

    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        var retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Max(1, (int)retryAfter.TotalSeconds)
            : 60;
        context.HttpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString();

        var problemDetails = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context.HttpContext,
            ProblemDetails = new Microsoft.AspNetCore.Mvc.ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too many requests",
                Detail = "The client rate limit was exceeded.",
                Instance = context.HttpContext.Request.Path,
                Extensions = { ["code"] = "rate_limited" }
            }
        });
    };
});

builder.Services.AddHttpClient("identity-health", client =>
{
    client.Timeout = TimeSpan.FromSeconds(3);
});

builder.Services.AddHealthChecks()
    .AddCheck<StoreHealthCheck>("store", tags: ["ready"])
    .AddCheck<UpstreamHealthCheck>("upstream", tags: ["ready"])
    .AddCheck<IdentityHealthCheck>("identity", tags: ["ready"]);

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages(async context =>
{
    var httpContext = context.HttpContext;
    if (httpContext.Response.HasStarted)
    {
        return;
    }

    var status = httpContext.Response.StatusCode;
    var (title, detail, code) = ProblemDetailsDescriptor.ForStatus(status);
    var problemDetails = httpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
    await problemDetails.WriteAsync(new ProblemDetailsContext
    {
        HttpContext = httpContext,
        ProblemDetails = new Microsoft.AspNetCore.Mvc.ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Instance = httpContext.Request.Path,
            Extensions = { ["code"] = code }
        }
    });
});

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/v1") ||
        context.Request.Path.StartsWithSegments("/v2"))
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
    }

    await next(context);
});

app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapGet("/health/live", () => Results.Ok(new { status = "ok" }))
    .AllowAnonymous();

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
    ResponseWriter = HealthResponseWriter.WriteAsync
}).AllowAnonymous();

var developerDocsEnabled = app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing");
if (developerDocsEnabled)
{
    app.MapOpenApi("/openapi/{documentName}.json");
    app.MapScalarApiReference("/scalar");
}

var v1 = app.MapGroup("/v1")
    .WithGroupName("v1")
    .WithTags("Persons")
    .RequireAuthorization()
    .RequireRateLimiting("per-client");

var v2 = app.MapGroup("/v2")
    .WithGroupName("v2")
    .WithTags("Persons")
    .RequireAuthorization()
    .RequireRateLimiting("per-client");

PersonEndpoints.Map(v1, v2);

using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<IStoreInitializer>()
        .InitializeAsync(CancellationToken.None);
}

app.Run();

public partial class Program;
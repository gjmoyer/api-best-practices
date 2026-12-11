using Gateway.Core.Ports;
using Gateway.Core.Services;
using Gateway.Infrastructure.Caching;
using Gateway.Infrastructure.Options;
using Gateway.Infrastructure.Outbox;
using Gateway.Infrastructure.Persistence.Sqlite;
using Gateway.Infrastructure.Upstream;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Gateway.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddGatewayInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<StoreOptions>()
            .Bind(configuration.GetSection(StoreOptions.SectionName))
            .Validate(options => string.Equals(options.Provider, "Sqlite", StringComparison.OrdinalIgnoreCase),
                "Only the Sqlite store provider is implemented in Phase 1.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                "Store:ConnectionString is required.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.SeedPath),
                "Store:SeedPath is required.")
            .ValidateOnStart();

        services.AddOptions<UpstreamOptions>()
            .Bind(configuration.GetSection(UpstreamOptions.SectionName))
            .Validate(options => Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out _),
                "Upstream:BaseUrl must be an absolute URI.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.ClientCertificatePath),
                "Upstream:ClientCertificatePath is required.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.ClientKeyPath),
                "Upstream:ClientKeyPath is required.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.CaCertificatePath),
                "Upstream:CaCertificatePath is required.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddHybridCache();

        services.AddSingleton<SqliteGatewayStore>();
        services.AddSingleton<IPersonDirectory>(provider => provider.GetRequiredService<SqliteGatewayStore>());
        services.AddSingleton<IEntitlementStore>(provider => provider.GetRequiredService<SqliteGatewayStore>());
        services.AddSingleton<IStoreInitializer>(provider => provider.GetRequiredService<SqliteGatewayStore>());
        services.AddSingleton<IStoreHealthCheck>(provider => provider.GetRequiredService<SqliteGatewayStore>());
        services.AddSingleton<IAuditWriter>(provider => provider.GetRequiredService<SqliteGatewayStore>());
        services.AddSingleton<ICorrectionWriter>(provider => provider.GetRequiredService<SqliteGatewayStore>());
        services.AddSingleton<ICorrectionReader>(provider => provider.GetRequiredService<SqliteGatewayStore>());
        services.AddSingleton<IOutboxStore>(provider => provider.GetRequiredService<SqliteGatewayStore>());
        services.AddSingleton<IPersonCache, HybridPersonCache>();
        services.AddHostedService<OutboxRelayService>();

        services.AddHttpClient<IUpstreamRecordSource, UpstreamRecordSource>((provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<UpstreamOptions>>().Value;
                client.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
                client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
            })
            .ConfigurePrimaryHttpMessageHandler(provider =>
                MtlsHttpHandlerFactory.Create(provider.GetRequiredService<IOptions<UpstreamOptions>>().Value))
            // The resilience pipeline's 2.5s total timeout is the effective bound for upstream data
            // calls. Upstream:TimeoutSeconds also sets the outer HttpClient.Timeout and is the
            // timeout used by the "upstream-health" client.
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(2.5);
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(1);
                options.Retry.MaxRetryAttempts = 3;
                options.Retry.Delay = TimeSpan.FromMilliseconds(100);
                options.Retry.BackoffType = Polly.DelayBackoffType.Exponential;
                options.Retry.UseJitter = true;
                options.CircuitBreaker.FailureRatio = 0.5;
                options.CircuitBreaker.MinimumThroughput = 5;
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(10);
                options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(10);
            });

        services.AddHttpClient("upstream-health", (provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<UpstreamOptions>>().Value;
                client.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
                client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
            })
            .ConfigurePrimaryHttpMessageHandler(provider =>
                MtlsHttpHandlerFactory.Create(provider.GetRequiredService<IOptions<UpstreamOptions>>().Value));

        services.AddSingleton<IUpstreamHealthProbe, UpstreamHealthProbe>();

        services.AddScoped(provider =>
        {
            var currentConfiguration = provider.GetRequiredService<IConfiguration>();
            var freshSeconds = int.TryParse(currentConfiguration["Cache:FreshSeconds"], out var configuredFreshSeconds)
                ? configuredFreshSeconds
                : 60;

            return new PersonQueryService(
                provider.GetRequiredService<IPersonDirectory>(),
                provider.GetRequiredService<IEntitlementStore>(),
                provider.GetRequiredService<IUpstreamRecordSource>(),
                provider.GetRequiredService<IPersonCache>(),
                provider.GetRequiredService<TimeProvider>(),
                TimeSpan.FromSeconds(freshSeconds));
        });

        return services;
    }
}
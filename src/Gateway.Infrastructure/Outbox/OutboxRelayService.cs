using Gateway.Core.Ports;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Gateway.Infrastructure.Outbox;

public sealed class OutboxRelayService(
    IServiceScopeFactory scopeFactory,
    ILogger<OutboxRelayService> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private const int BatchSize = 50;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessPendingOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Outbox relay iteration failed; pending rows remain durable.");
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    internal async Task ProcessPendingOnceAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
        var pending = await store.GetPendingOutboxAsync(BatchSize, cancellationToken);

        foreach (var message in pending)
        {
            try
            {
                logger.LogInformation(
                    "Outbox event {EventType} {OutboxMessageId}",
                    message.EventType,
                    message.Id);
                logger.LogDebug(
                    "Outbox payload {OutboxMessageId} {Payload}",
                    message.Id,
                    message.Payload);

                await store.MarkOutboxSentAsync(message.Id, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Outbox delivery failed for {OutboxMessageId}.", message.Id);
                var attempts = message.Attempts > int.MaxValue ? int.MaxValue : (int)message.Attempts;
                await store.MarkOutboxFailedAsync(message.Id, exception.Message, attempts, cancellationToken);
            }
        }
    }
}
using System.Text.Json;
using NotificationService.Core.Delivery;
using NotificationService.Infrastructure.Delivery;
using NotificationService.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NotificationService.Worker;

public sealed class DeliveryConsumer(IServiceScopeFactory scopes, RabbitTransport rabbit,
    DeliverySubscription subscription, ILogger<DeliveryConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await rabbit.ConnectAsync(stoppingToken);
                await using var channel = await connection.CreateChannelAsync(
                    new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
                    stoppingToken);
                await RabbitTransport.DeclareAsync(channel, stoppingToken);
                await channel.BasicQosAsync(0, 1, false, stoppingToken);
                var consumer = new AsyncEventingBasicConsumer(channel);
                var subscriptionEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                consumer.UnregisteredAsync += (_, _) =>
                {
                    subscription.SetActive(false);
                    subscriptionEnded.TrySetResult();
                    return Task.CompletedTask;
                };
                consumer.ShutdownAsync += (_, _) =>
                {
                    subscription.SetActive(false);
                    subscriptionEnded.TrySetResult();
                    return Task.CompletedTask;
                };
                consumer.ReceivedAsync += async (_, delivery) =>
                {
                    DeliveryMessage? message;
                    try { message = JsonSerializer.Deserialize<DeliveryMessage>(delivery.Body.Span); }
                    catch (JsonException) { message = null; }
                    try
                    {
                        if (message is null || message.NotificationId == Guid.Empty || message.Generation < 1)
                        {
                            await channel.BasicNackAsync(delivery.DeliveryTag, false, false, stoppingToken);
                            return;
                        }
                        await HandleAsync(channel, delivery, message, stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        // Закрытие канала вернёт неподтверждённое сообщение в очередь.
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Could not settle delivery {DeliveryTag}; resetting the channel",
                            delivery.DeliveryTag);
                        subscription.SetActive(false);
                        subscriptionEnded.TrySetResult();
                    }
                };
                await channel.BasicConsumeAsync(RabbitTransport.Queue, false, consumer, stoppingToken);
                subscription.SetActive(!subscriptionEnded.Task.IsCompleted);
                try { await subscriptionEnded.Task.WaitAsync(stoppingToken); }
                finally { subscription.SetActive(false); }
                if (!stoppingToken.IsCancellationRequested)
                    logger.LogWarning("RabbitMQ delivery subscription ended; registering a new consumer");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "RabbitMQ consumer disconnected; retrying");
                try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs delivery, DeliveryMessage message,
        CancellationToken ct)
    {
        var failures = RabbitTransport.ConsumerFailures(delivery);
        ProcessingResult result;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<DeliveryProcessor>();
            result = await processor.ProcessAsync(message, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var quarantine = failures >= RabbitTransport.MaxConsumerRetries;
            logger.LogError(ex, "Unexpected delivery failure for {NotificationId}; retry count {Failures}, quarantine {Quarantine}",
                message.NotificationId, failures, quarantine);
            await DeferAsync(channel, delivery, failures + 1, quarantine, ct);
            return;
        }
        if (result == ProcessingResult.Busy)
        {
            await DeferAsync(channel, delivery, failures, quarantine: false, ct);
            return;
        }
        await channel.BasicAckAsync(delivery.DeliveryTag, false, ct);
        logger.LogInformation("Handled {NotificationId}, generation {Generation}: {Result}",
            message.NotificationId, message.Generation, result);
    }

    private static async Task DeferAsync(IChannel channel, BasicDeliverEventArgs delivery, int failures,
        bool quarantine, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await RabbitTransport.PublishDeferredAsync(channel, delivery, failures, quarantine, timeout.Token);
        await channel.BasicAckAsync(delivery.DeliveryTag, false, ct);
    }
}

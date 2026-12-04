using System.Text.Json;
using NotificationService.Core.Delivery;
using NotificationService.Infrastructure.Delivery;
using NotificationService.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NotificationService.Worker;

public sealed class DeliveryConsumer(IServiceScopeFactory scopes, RabbitTransport rabbit,
    ILogger<DeliveryConsumer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await rabbit.ConnectAsync(stoppingToken);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                await RabbitTransport.DeclareAsync(channel, stoppingToken);
                await channel.BasicQosAsync(0, 1, false, stoppingToken);
                var consumer = new AsyncEventingBasicConsumer(channel);
                var subscriptionEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                consumer.UnregisteredAsync += (_, _) =>
                {
                    subscriptionEnded.TrySetResult();
                    return Task.CompletedTask;
                };
                consumer.ShutdownAsync += (_, _) =>
                {
                    subscriptionEnded.TrySetResult();
                    return Task.CompletedTask;
                };
                consumer.ReceivedAsync += async (_, delivery) =>
                {
                    DeliveryMessage? message;
                    try { message = JsonSerializer.Deserialize<DeliveryMessage>(delivery.Body.Span); }
                    catch (JsonException) { message = null; }
                    if (message is null || message.NotificationId == Guid.Empty || message.Generation < 1)
                    {
                        await channel.BasicNackAsync(delivery.DeliveryTag, false, false, stoppingToken);
                        return;
                    }
                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        var processor = scope.ServiceProvider.GetRequiredService<DeliveryProcessor>();
                        var result = await processor.ProcessAsync(message, stoppingToken);
                        if (result == ProcessingResult.Busy)
                        {
                            await Task.Delay(500, stoppingToken);
                            await channel.BasicNackAsync(delivery.DeliveryTag, false, true, stoppingToken);
                        }
                        else
                        {
                            await channel.BasicAckAsync(delivery.DeliveryTag, false, stoppingToken);
                            logger.LogInformation("Handled {NotificationId}, generation {Generation}: {Result}",
                                message.NotificationId, message.Generation, result);
                        }
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        // Закрытие канала вернёт неподтверждённое сообщение в очередь.
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Processing failed for {NotificationId}; requeueing", message.NotificationId);
                        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
                        if (channel.IsOpen)
                            await channel.BasicNackAsync(delivery.DeliveryTag, false, true, stoppingToken);
                    }
                };
                await channel.BasicConsumeAsync(RabbitTransport.Queue, false, consumer, stoppingToken);
                await subscriptionEnded.Task.WaitAsync(stoppingToken);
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
}

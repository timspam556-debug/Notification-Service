using System.Text.Json;
using Microsoft.Extensions.Options;
using NotificationService.Core.Delivery;
using NotificationService.Core.Domain;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NotificationService.Infrastructure.Messaging;

public sealed class RabbitOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string Username { get; set; } = "notifications";
    public string Password { get; set; } = "notifications";
}

public sealed class RabbitTransport(IOptions<RabbitOptions> options)
{
    public const string Exchange = "notifications.exchange";
    public const string Queue = "notifications.delivery";
    public const string DeadExchange = "notifications.dead.exchange";
    public const string DeadQueue = "notifications.dead";
    private const string RetryQueue = "notifications.consumer-retry";
    private const string RetryHeader = "notification-consumer-failures";
    public const int MaxConsumerRetries = 3;

    public Task<IConnection> ConnectAsync(CancellationToken ct)
    {
        var settings = options.Value;
        var factory = new ConnectionFactory
        {
            HostName = settings.Host,
            Port = settings.Port,
            UserName = settings.Username,
            Password = settings.Password,
            AutomaticRecoveryEnabled = false,
            RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
            RequestedHeartbeat = TimeSpan.FromSeconds(15)
        };
        return factory.CreateConnectionAsync(ct);
    }

    public static async Task DeclareAsync(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(Exchange, ExchangeType.Direct, durable: true, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(DeadExchange, ExchangeType.Direct, durable: true, cancellationToken: ct);
        await channel.QueueDeclareAsync(DeadQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await channel.QueueBindAsync(DeadQueue, DeadExchange, "dead", cancellationToken: ct);
        await channel.QueueDeclareAsync(Queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-dead-letter-exchange"] = DeadExchange,
                ["x-dead-letter-routing-key"] = "dead"
            }, cancellationToken: ct);
        await channel.QueueBindAsync(Queue, Exchange, "deliver", cancellationToken: ct);
        await channel.QueueDeclareAsync(RetryQueue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum",
                ["x-message-ttl"] = 5000,
                ["x-overflow"] = "reject-publish",
                ["x-dead-letter-strategy"] = "at-least-once",
                ["x-dead-letter-exchange"] = Exchange,
                ["x-dead-letter-routing-key"] = "deliver"
            }, cancellationToken: ct);
    }

    public static ValueTask PublishAsync(IChannel channel, OutboxMessage message, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new DeliveryMessage(message.NotificationId, message.Generation));
        var properties = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            MessageId = message.Id.ToString(),
            Type = message.EventType
        };
        return channel.BasicPublishAsync(
            message.EventType == "DeadLetter" ? DeadExchange : Exchange,
            message.EventType == "DeadLetter" ? "dead" : "deliver",
            mandatory: true, basicProperties: properties, body: body, cancellationToken: ct);
    }

    public static int ConsumerFailures(BasicDeliverEventArgs delivery) =>
        delivery.BasicProperties.Headers?.TryGetValue(RetryHeader, out var value) == true &&
        value is int failures && failures >= 0 ? failures : 0;

    public static ValueTask PublishDeferredAsync(IChannel channel, BasicDeliverEventArgs delivery,
        int failures, bool quarantine, CancellationToken ct)
    {
        var properties = new BasicProperties
        {
            Persistent = true,
            ContentType = delivery.BasicProperties.ContentType,
            MessageId = delivery.BasicProperties.MessageId,
            Type = quarantine ? "ConsumerFailure" : delivery.BasicProperties.Type,
            Headers = new Dictionary<string, object?> { [RetryHeader] = failures }
        };
        return channel.BasicPublishAsync(quarantine ? DeadExchange : "",
            quarantine ? "dead" : RetryQueue, mandatory: true, properties, delivery.Body, ct);
    }
}

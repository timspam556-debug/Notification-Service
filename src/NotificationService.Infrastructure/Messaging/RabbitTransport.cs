using System.Text.Json;
using Microsoft.Extensions.Options;
using NotificationService.Core.Delivery;
using NotificationService.Core.Domain;
using RabbitMQ.Client;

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
}

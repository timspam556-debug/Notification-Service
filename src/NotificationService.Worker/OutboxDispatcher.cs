using Microsoft.EntityFrameworkCore;
using NotificationService.Core.Domain;
using NotificationService.Infrastructure.Messaging;
using NotificationService.Infrastructure.Persistence;
using RabbitMQ.Client;

namespace NotificationService.Worker;

public sealed class OutboxDispatcher(IServiceScopeFactory scopes, RabbitTransport rabbit,
    TimeProvider clock, ILogger<OutboxDispatcher> logger) : BackgroundService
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
                while (!stoppingToken.IsCancellationRequested && channel.IsOpen)
                {
                    if (!await DispatchOneAsync(channel, stoppingToken))
                        await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Outbox dispatcher disconnected; retrying");
                try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task<bool> DispatchOneAsync(IChannel channel, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        // Разные экземпляры dispatcher берут разные строки.
        var rows = await db.OutboxMessages.FromSqlInterpolated($"""
            SELECT * FROM "OutboxMessages"
            WHERE "PublishedAt" IS NULL AND "AvailableAt" <= {now}
            ORDER BY "CreatedAt", "Id" LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        var message = rows.SingleOrDefault();
        if (message is null)
            return false;
        message.AttemptsCount++;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await RabbitTransport.PublishAsync(channel, message, timeout.Token);
            message.PublishedAt = clock.GetUtcNow();
            message.LastError = null;
            if (message.EventType == "Deliver")
            {
                // Consumer мог уже взять сообщение: Processing/Sent не переводим назад в Queued.
                await db.Notifications
                    .Where(n => n.Id == message.NotificationId && n.Generation == message.Generation &&
                        n.Status == NotificationStatus.Pending)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(n => n.Status, NotificationStatus.Queued)
                        .SetProperty(n => n.UpdatedAt, now), ct);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            message.LastError = ex.GetType().Name;
            message.AvailableAt = clock.GetUtcNow().AddSeconds(5);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            throw;
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        logger.LogInformation("Published outbox {OutboxId} for {NotificationId}", message.Id, message.NotificationId);
        return true;
    }
}

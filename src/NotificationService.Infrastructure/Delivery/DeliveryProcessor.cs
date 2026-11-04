using Microsoft.EntityFrameworkCore;
using NotificationService.Core.Delivery;
using NotificationService.Core.Domain;
using NotificationService.Infrastructure.Persistence;
using Npgsql;

namespace NotificationService.Infrastructure.Delivery;

public enum ProcessingResult { Completed, Duplicate, Busy }

public sealed class DeliveryProcessor(NotificationDbContext db, IEmailSender sender, TimeProvider clock)
{
    public async Task<ProcessingResult> ProcessAsync(DeliveryMessage message, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        // Один session lock на уведомление. Сохраняется между транзакциями и освобождается при обрыве соединения.
        var lockId = BitConverter.ToInt64(message.NotificationId.ToByteArray(), 0);
        await using var acquire = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
        acquire.Parameters.AddWithValue("key", lockId);
        if (!Equals(await acquire.ExecuteScalarAsync(ct), true))
            return ProcessingResult.Busy;

        try
        {
            Notification notification;
            DeliveryAttempt attempt;
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                var rows = await db.Notifications.FromSqlInterpolated(
                    $"""SELECT * FROM "Notifications" WHERE "Id" = {message.NotificationId} FOR UPDATE""").ToListAsync(ct);
                var found = rows.SingleOrDefault();
                if (found is null || found.Generation != message.Generation ||
                    found.Status is NotificationStatus.Sent or NotificationStatus.Failed)
                    return ProcessingResult.Duplicate;
                notification = found;
                var now = clock.GetUtcNow();

                if (notification.Status == NotificationStatus.Processing)
                {
                    // Другой процесс потерял соединение/упал после начала попытки.
                    // Исход SMTP неизвестен: фиксируем это явно, применяем обычный лимит retry.
                    attempt = await db.DeliveryAttempts.SingleAsync(
                        x => x.NotificationId == notification.Id && x.AttemptNumber == notification.AttemptsCount, ct);
                    FinishFailure(notification, attempt, "Previous attempt interrupted; delivery outcome unknown.", true, now);
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    return ProcessingResult.Completed;
                }

                if (notification.Status == NotificationStatus.Pending)
                    notification.MarkQueued(now);
                notification.BeginAttempt(now);
                attempt = new DeliveryAttempt
                {
                    NotificationId = notification.Id,
                    AttemptNumber = notification.AttemptsCount,
                    StartedAt = now
                };
                db.DeliveryAttempts.Add(attempt);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            // Processing и начало попытки уже видны через API; session lock всё ещё удерживается.
            DeliveryException? failure = null;
            try { await sender.SendAsync(notification, ct); }
            catch (DeliveryException ex) { failure = ex; }

            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                var now = clock.GetUtcNow();
                if (failure is null)
                {
                    notification.MarkSent(now);
                    attempt.Status = "Sent";
                    attempt.CompletedAt = now;
                }
                else
                {
                    FinishFailure(notification, attempt, failure.Message, failure.Retryable, now);
                }
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            return ProcessingResult.Completed;
        }
        finally
        {
            // Если соединение разорвано, PostgreSQL освобождает lock сам.
            if (connection.State == System.Data.ConnectionState.Open)
            {
                await using var release = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", connection)
                {
                    CommandTimeout = 5
                };
                release.Parameters.AddWithValue("key", lockId);
                await release.ExecuteScalarAsync(CancellationToken.None);
            }
        }
    }

    private void FinishFailure(Notification notification, DeliveryAttempt attempt, string error, bool retryable, DateTimeOffset now)
    {
        notification.FailAttempt(error, retryable, now);
        attempt.Status = "Failed";
        attempt.ErrorMessage = notification.LastError;
        attempt.CompletedAt = now;
        if (notification.Status == NotificationStatus.Pending)
        {
            notification.AdvanceGeneration();
            db.OutboxMessages.Add(OutboxMessage.For(notification, now, RetrySchedule.Delay(notification.AttemptsInCycle)));
        }
        else
        {
            db.OutboxMessages.Add(OutboxMessage.For(notification, now, deadLetter: true));
        }
    }
}

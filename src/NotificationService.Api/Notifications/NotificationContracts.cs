using System.Security.Cryptography;
using System.Text.Json;
using NotificationService.Core.Domain;

namespace NotificationService.Api.Notifications;

public sealed record CreateNotificationRequest(string? Recipient, string? Subject, string? Message, string? Channel);

public sealed record NotificationResponse(
    Guid Id, string Recipient, string Subject, string Message, string Channel, string Status,
    int AttemptsCount, int AttemptsInCycle, int MaxAttempts, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, DateTimeOffset? SentAt, string? LastError)
{
    public static NotificationResponse From(Notification n) => new(
        n.Id, n.Recipient, n.Subject, n.Message, n.Channel.ToString(), n.Status.ToString(),
        n.AttemptsCount, n.AttemptsInCycle, n.MaxAttempts, n.CreatedAt, n.UpdatedAt, n.SentAt, n.LastError);
}

public static class NotificationInput
{
    public static Notification Create(CreateNotificationRequest request, string key, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || key.Any(char.IsControl))
            throw new ArgumentException("Заголовок Idempotency-Key обязателен: от 1 до 128 символов без управляющих символов.");
        if (!string.Equals(request.Channel, "Email", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Поддерживается только channel = Email.");
        // Нормализация совпадает с моделью. Порядок полей сериализации фиксирован.
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            recipient = request.Recipient?.Trim(),
            subject = request.Subject,
            message = request.Message,
            channel = "Email"
        })));
        return new Notification(request.Recipient!, request.Subject!, request.Message!,
            NotificationChannel.Email, now, idempotencyKey: key, requestHash: hash);
    }
}

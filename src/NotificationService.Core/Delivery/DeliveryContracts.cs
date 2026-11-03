using NotificationService.Core.Domain;

namespace NotificationService.Core.Delivery;

public sealed record DeliveryMessage(Guid NotificationId, int Generation);

public interface IEmailSender
{
    Task SendAsync(Notification notification, CancellationToken cancellationToken);
}

public sealed class DeliveryException(string message, bool retryable, Exception? inner = null)
    : Exception(message, inner)
{
    public bool Retryable { get; } = retryable;
}

public static class RetrySchedule
{
    // 5, 10, 20... секунд; верхняя граница — 5 минут.
    public static TimeSpan Delay(int attemptNumber) =>
        TimeSpan.FromSeconds(Math.Min(300, 5 * Math.Pow(2, Math.Clamp(attemptNumber - 1, 0, 10))));
}

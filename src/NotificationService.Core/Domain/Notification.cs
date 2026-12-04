using System.Text.Json.Serialization;
using System.Net.Mail;

namespace NotificationService.Core.Domain;

/// <summary>
/// Уведомление и правила его обработки. Не выполняет сетевых запросов.
/// </summary>
public sealed class Notification
{
    [JsonConstructor]
    private Notification() { Recipient = Subject = Message = string.Empty; }

    [JsonInclude]
    public Guid Id { get; private set; }
    [JsonInclude]
    public string Recipient { get; private set; }
    [JsonInclude]
    public string Subject { get; private set; }
    [JsonInclude]
    public string Message { get; private set; }
    [JsonInclude]
    public NotificationChannel Channel { get; private set; }
    [JsonInclude]
    public NotificationStatus Status { get; private set; }
    [JsonInclude]
    public int AttemptsCount { get; private set; }
    [JsonInclude]
    public int AttemptsInCycle { get; private set; }
    [JsonInclude]
    public int Generation { get; private set; } = 1;
    [JsonInclude]
    public string? IdempotencyKey { get; private set; }
    [JsonInclude]
    public string? RequestHash { get; private set; }
    [JsonInclude]
    public int MaxAttempts { get; private set; }
    [JsonInclude]
    public DateTimeOffset CreatedAt { get; private set; }
    [JsonInclude]
    public DateTimeOffset UpdatedAt { get; private set; }
    [JsonInclude]
    public DateTimeOffset? SentAt { get; private set; }
    [JsonInclude]
    public string? LastError { get; private set; }

    public Notification(
        string recipient,
        string subject,
        string message,
        NotificationChannel channel,
        DateTimeOffset createdAt,
        int maxAttempts = 3, string? idempotencyKey = null, string? requestHash = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        if (channel != NotificationChannel.Email)
            throw new ArgumentOutOfRangeException(nameof(channel), "Поддерживается только Email.");

        recipient = recipient.Trim();
        if (recipient.Length > 254 ||
            !MailAddress.TryCreate(recipient, out var address) ||
            !string.Equals(address.Address, recipient, StringComparison.Ordinal))
            throw new ArgumentException("Укажите один email-адрес без имени получателя.", nameof(recipient));

        if (subject.Length > 200 || subject.Contains('\r') || subject.Contains('\n') || subject.Contains('\0'))
            throw new ArgumentException("Тема должна содержать до 200 символов без переносов строк и нулевого символа.", nameof(subject));

        if (message.Length > 100_000)
            throw new ArgumentException("Текст должен содержать не более 100000 символов.", nameof(message));
        if (message.Contains('\0'))
            throw new ArgumentException("Текст не должен содержать нулевой символ.", nameof(message));

        if (maxAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), "Нужна хотя бы одна попытка.");

        Id = Guid.NewGuid();
        IdempotencyKey = idempotencyKey;
        RequestHash = requestHash;
        Recipient = recipient;
        Subject = subject;
        Message = message;
        Channel = channel;
        Status = NotificationStatus.Pending;
        MaxAttempts = maxAttempts;
        CreatedAt = createdAt.ToUniversalTime();
        UpdatedAt = CreatedAt;
    }

    public void MarkQueued(DateTimeOffset now)
    {
        RequireStatus(NotificationStatus.Pending);
        Status = NotificationStatus.Queued;
        UpdatedAt = now.ToUniversalTime();
    }

    public void BeginAttempt(DateTimeOffset now)
    {
        RequireStatus(NotificationStatus.Queued);
        if (AttemptsInCycle >= MaxAttempts)
            throw new InvalidOperationException("Лимит попыток исчерпан.");

        AttemptsCount++;
        AttemptsInCycle++;
        Status = NotificationStatus.Processing;
        UpdatedAt = now.ToUniversalTime();
    }

    public void MarkSent(DateTimeOffset now)
    {
        RequireStatus(NotificationStatus.Processing);
        Status = NotificationStatus.Sent;
        SentAt = now.ToUniversalTime();
        UpdatedAt = SentAt.Value;
        LastError = null;
    }

    /// <summary>
    /// Провайдер определяет, является ли ошибка временной.
    /// Планирование задержки и запись Outbox добавятся в компоненте обработки.
    /// </summary>
    public void FailAttempt(string error, bool retryable, DateTimeOffset now)
    {
        RequireStatus(NotificationStatus.Processing);
        ArgumentException.ThrowIfNullOrWhiteSpace(error);

        LastError = error.Length > 2000 ? error[..2000] : error;
        Status = retryable && AttemptsInCycle < MaxAttempts
            ? NotificationStatus.Pending
            : NotificationStatus.Failed;
        UpdatedAt = now.ToUniversalTime();
    }

    public void RequestRetry(DateTimeOffset now)
    {
        RequireStatus(NotificationStatus.Failed);
        AttemptsInCycle = 0;
        Generation++;
        Status = NotificationStatus.Pending;
        LastError = null;
        UpdatedAt = now.ToUniversalTime();
    }

    public void AdvanceGeneration()
    {
        RequireStatus(NotificationStatus.Pending);
        Generation++;
    }

    private void RequireStatus(NotificationStatus expected)
    {
        if (Status != expected)
            throw new InvalidOperationException(
                $"Операция требует статуса {expected}; текущий статус — {Status}.");
    }
}

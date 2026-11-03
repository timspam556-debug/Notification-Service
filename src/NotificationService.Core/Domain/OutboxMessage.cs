namespace NotificationService.Core.Domain;

public sealed class OutboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid NotificationId { get; set; }
    public int Generation { get; set; }
    public string EventType { get; set; } = "Deliver";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset AvailableAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public int AttemptsCount { get; set; }
    public string? LastError { get; set; }

    public static OutboxMessage For(Notification notification, DateTimeOffset now,
        TimeSpan delay = default, bool deadLetter = false) => new()
    {
        NotificationId = notification.Id,
        Generation = notification.Generation,
        EventType = deadLetter ? "DeadLetter" : "Deliver",
        CreatedAt = now,
        AvailableAt = now + delay
    };
}

namespace NotificationService.Core.Domain;

public enum NotificationStatus
{
    Pending,
    Queued,
    Processing,
    Sent,
    Failed
}

using NotificationService.Api.Notifications;
using NotificationService.Core.Domain;
using NotificationService.Core.Delivery;
using Xunit;

namespace NotificationService.Api.Tests;

public sealed class NotificationInputTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static CreateNotificationRequest Request => new("user@example.com", "Subject", "Body", "Email");

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("invalid\nkey")]
    public void InvalidKeyIsRejected(string key) =>
        Assert.Throws<ArgumentException>(() => NotificationInput.Create(Request, key, Now));

    [Fact]
    public void HashIsStableForNormalizedInput()
    {
        var a = NotificationInput.Create(Request, "key", Now);
        var b = NotificationInput.Create(Request with { Recipient = " user@example.com ", Channel = "email" }, "key", Now);
        Assert.Equal(a.RequestHash, b.RequestHash);
        Assert.NotEqual(a.Id, b.Id);
    }

    [Fact]
    public void DifferentPayloadHasDifferentHash()
    {
        var a = NotificationInput.Create(Request, "key", Now);
        var b = NotificationInput.Create(Request with { Message = "Different" }, "key", Now);
        Assert.NotEqual(a.RequestHash, b.RequestHash);
    }

    [Fact]
    public void ManualRetryKeepsHistoryAndChangesGeneration()
    {
        var n = NotificationInput.Create(Request, "key", Now);
        n.MarkQueued(Now);
        n.BeginAttempt(Now);
        n.FailAttempt("permanent failure", false, Now);
        n.RequestRetry(Now);
        Assert.Equal(NotificationStatus.Pending, n.Status);
        Assert.Equal(1, n.AttemptsCount);
        Assert.Equal(0, n.AttemptsInCycle);
        Assert.Equal(2, n.Generation);
        Assert.Null(n.LastError);
        Assert.Throws<InvalidOperationException>(() => n.RequestRetry(Now));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(100, 300)]
    public void BackoffIsExponentialAndBounded(int attempt, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), RetrySchedule.Delay(attempt));
}

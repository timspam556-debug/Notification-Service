using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using NotificationService.Infrastructure.Persistence;
using Xunit;

namespace NotificationService.Api.Tests;

public sealed class PersistenceModelTests
{
    [Fact]
    public void InitialMigrationMatchesCurrentModel()
    {
        using var db = new NotificationDbContext(new DbContextOptionsBuilder<NotificationDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused").Options);
        Assert.False(db.Database.HasPendingModelChanges());
        var sql = db.GetService<IMigrator>().GenerateScript();
        Assert.Contains("CREATE TABLE \"Notifications\"", sql);
        Assert.Contains("CREATE TABLE \"DeliveryAttempts\"", sql);
        Assert.Contains("CREATE TABLE \"OutboxMessages\"", sql);
    }
}

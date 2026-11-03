using Microsoft.EntityFrameworkCore;
using NotificationService.Core.Domain;

namespace NotificationService.Infrastructure.Persistence;

public sealed class NotificationDbContext(DbContextOptions<NotificationDbContext> options) : DbContext(options)
{
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<DeliveryAttempt> DeliveryAttempts => Set<DeliveryAttempt>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder model) => ConfigureModel(model);

    public static void ConfigureModel(ModelBuilder model)
    {
        var n = model.Entity<Notification>();
        n.ToTable("Notifications");
        n.HasKey(x => x.Id);
        n.Property(x => x.Recipient).HasMaxLength(254).IsRequired();
        n.Property(x => x.Subject).HasMaxLength(200).IsRequired();
        n.Property(x => x.Message).HasMaxLength(100000).IsRequired();
        n.Property(x => x.Channel).HasConversion<string>().HasMaxLength(20);
        n.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        n.Property(x => x.IdempotencyKey).HasMaxLength(128);
        n.Property(x => x.RequestHash).HasMaxLength(64);
        n.Property(x => x.LastError).HasMaxLength(2000);
        n.HasIndex(x => x.IdempotencyKey).IsUnique();
        n.HasIndex(x => new { x.Status, x.CreatedAt });
        n.HasIndex(x => new { x.Recipient, x.CreatedAt });
        var a = model.Entity<DeliveryAttempt>();
        a.ToTable("DeliveryAttempts");
        a.HasKey(x => x.Id);
        a.Property(x => x.Status).HasMaxLength(20);
        a.Property(x => x.ErrorMessage).HasMaxLength(2000);
        a.HasOne<Notification>().WithMany().HasForeignKey(x => x.NotificationId).OnDelete(DeleteBehavior.Cascade);
        a.HasIndex(x => new { x.NotificationId, x.AttemptNumber }).IsUnique();
        var o = model.Entity<OutboxMessage>();
        o.ToTable("OutboxMessages");
        o.HasKey(x => x.Id);
        o.Property(x => x.EventType).HasMaxLength(30);
        o.Property(x => x.LastError).HasMaxLength(2000);
        o.HasOne<Notification>().WithMany().HasForeignKey(x => x.NotificationId).OnDelete(DeleteBehavior.Cascade);
        o.HasIndex(x => new { x.AvailableAt, x.CreatedAt }).HasFilter("\"PublishedAt\" IS NULL");
    }
}

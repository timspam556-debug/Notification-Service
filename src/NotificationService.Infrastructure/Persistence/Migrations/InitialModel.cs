using Microsoft.EntityFrameworkCore;

namespace NotificationService.Infrastructure.Persistence.Migrations;

// Замороженное описание начальной схемы; не зависит от текущих CLR-классов.
internal static class InitialModel
{
    public static void Build(ModelBuilder model)
    {
        model.HasAnnotation("ProductVersion", "10.0.0");
        model.HasAnnotation("Relational:MaxIdentifierLength", 63);
        NpgsqlModelBuilderExtensions.UseIdentityByDefaultColumns(model);
        model.Entity("NotificationService.Core.Domain.Notification", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            b.Property<string>("Recipient").IsRequired().HasMaxLength(254).HasColumnType("character varying(254)");
            b.Property<string>("Subject").IsRequired().HasMaxLength(200).HasColumnType("character varying(200)");
            b.Property<string>("Message").IsRequired().HasMaxLength(100000).HasColumnType("character varying(100000)");
            b.Property<string>("Channel").IsRequired().HasMaxLength(20).HasColumnType("character varying(20)");
            b.Property<string>("Status").IsRequired().HasMaxLength(20).HasColumnType("character varying(20)");
            b.Property<int>("AttemptsCount").HasColumnType("integer");
            b.Property<int>("AttemptsInCycle").HasColumnType("integer");
            b.Property<int>("MaxAttempts").HasColumnType("integer");
            b.Property<int>("Generation").HasColumnType("integer");
            b.Property<string>("IdempotencyKey").HasMaxLength(128).HasColumnType("character varying(128)");
            b.Property<string>("RequestHash").HasMaxLength(64).HasColumnType("character varying(64)");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone");
            b.Property<DateTimeOffset>("UpdatedAt").HasColumnType("timestamp with time zone");
            b.Property<DateTimeOffset?>("SentAt").HasColumnType("timestamp with time zone");
            b.Property<string>("LastError").HasMaxLength(2000).HasColumnType("character varying(2000)");
            b.HasKey("Id");
            b.HasIndex("IdempotencyKey").IsUnique();
            b.HasIndex("Status", "CreatedAt");
            b.HasIndex("Recipient", "CreatedAt");
            b.ToTable("Notifications");
        });
        model.Entity("NotificationService.Core.Domain.DeliveryAttempt", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            b.Property<Guid>("NotificationId").HasColumnType("uuid");
            b.Property<int>("AttemptNumber").HasColumnType("integer");
            b.Property<string>("Status").IsRequired().HasMaxLength(20).HasColumnType("character varying(20)");
            b.Property<string>("ErrorMessage").HasMaxLength(2000).HasColumnType("character varying(2000)");
            b.Property<DateTimeOffset>("StartedAt").HasColumnType("timestamp with time zone");
            b.Property<DateTimeOffset?>("CompletedAt").HasColumnType("timestamp with time zone");
            b.HasKey("Id");
            b.HasIndex("NotificationId", "AttemptNumber").IsUnique();
            b.ToTable("DeliveryAttempts");
        });
        model.Entity("NotificationService.Core.Domain.OutboxMessage", b =>
        {
            b.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
            b.Property<Guid>("NotificationId").HasColumnType("uuid");
            b.Property<int>("Generation").HasColumnType("integer");
            b.Property<string>("EventType").IsRequired().HasMaxLength(30).HasColumnType("character varying(30)");
            b.Property<DateTimeOffset>("CreatedAt").HasColumnType("timestamp with time zone");
            b.Property<DateTimeOffset>("AvailableAt").HasColumnType("timestamp with time zone");
            b.Property<DateTimeOffset?>("PublishedAt").HasColumnType("timestamp with time zone");
            b.Property<int>("AttemptsCount").HasColumnType("integer");
            b.Property<string>("LastError").HasMaxLength(2000).HasColumnType("character varying(2000)");
            b.HasKey("Id");
            b.HasIndex("NotificationId");
            b.HasIndex("AvailableAt", "CreatedAt").HasFilter("\"PublishedAt\" IS NULL");
            b.ToTable("OutboxMessages");
        });
        model.Entity("NotificationService.Core.Domain.DeliveryAttempt", b =>
        {
            b.HasOne("NotificationService.Core.Domain.Notification", null).WithMany()
                .HasForeignKey("NotificationId").OnDelete(DeleteBehavior.Cascade).IsRequired();
        });
        model.Entity("NotificationService.Core.Domain.OutboxMessage", b =>
        {
            b.HasOne("NotificationService.Core.Domain.Notification", null).WithMany()
                .HasForeignKey("NotificationId").OnDelete(DeleteBehavior.Cascade).IsRequired();
        });
    }
}

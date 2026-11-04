using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace NotificationService.Infrastructure.Persistence.Migrations;

[DbContext(typeof(NotificationDbContext))]
[Migration("202611030001_InitialSchema")]
public sealed class InitialSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "Notifications" (
            "Id" uuid PRIMARY KEY,
            "Recipient" varchar(254) NOT NULL,
            "Subject" varchar(200) NOT NULL,
            "Message" varchar(100000) NOT NULL,
            "Channel" varchar(20) NOT NULL,
            "Status" varchar(20) NOT NULL,
            "AttemptsCount" integer NOT NULL,
            "AttemptsInCycle" integer NOT NULL,
            "MaxAttempts" integer NOT NULL,
            "Generation" integer NOT NULL,
            "IdempotencyKey" varchar(128),
            "RequestHash" varchar(64),
            "CreatedAt" timestamp with time zone NOT NULL,
            "UpdatedAt" timestamp with time zone NOT NULL,
            "SentAt" timestamp with time zone,
            "LastError" varchar(2000)
        );
        CREATE UNIQUE INDEX "IX_Notifications_IdempotencyKey" ON "Notifications" ("IdempotencyKey");
        CREATE INDEX "IX_Notifications_Status_CreatedAt" ON "Notifications" ("Status", "CreatedAt");
        CREATE INDEX "IX_Notifications_Recipient_CreatedAt" ON "Notifications" ("Recipient", "CreatedAt");
        CREATE TABLE "DeliveryAttempts" (
            "Id" uuid PRIMARY KEY,
            "NotificationId" uuid NOT NULL REFERENCES "Notifications" ("Id") ON DELETE CASCADE,
            "AttemptNumber" integer NOT NULL,
            "Status" varchar(20) NOT NULL,
            "ErrorMessage" varchar(2000),
            "StartedAt" timestamp with time zone NOT NULL,
            "CompletedAt" timestamp with time zone
        );
        CREATE UNIQUE INDEX "IX_DeliveryAttempts_NotificationId_AttemptNumber"
            ON "DeliveryAttempts" ("NotificationId", "AttemptNumber");
        CREATE TABLE "OutboxMessages" (
            "Id" uuid PRIMARY KEY,
            "NotificationId" uuid NOT NULL REFERENCES "Notifications" ("Id") ON DELETE CASCADE,
            "Generation" integer NOT NULL,
            "EventType" varchar(30) NOT NULL,
            "CreatedAt" timestamp with time zone NOT NULL,
            "AvailableAt" timestamp with time zone NOT NULL,
            "PublishedAt" timestamp with time zone,
            "AttemptsCount" integer NOT NULL,
            "LastError" varchar(2000)
        );
        CREATE INDEX "IX_OutboxMessages_NotificationId" ON "OutboxMessages" ("NotificationId");
        CREATE INDEX "IX_OutboxMessages_AvailableAt_CreatedAt"
            ON "OutboxMessages" ("AvailableAt", "CreatedAt") WHERE "PublishedAt" IS NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE "OutboxMessages";
        DROP TABLE "DeliveryAttempts";
        DROP TABLE "Notifications";
        """);

    protected override void BuildTargetModel(ModelBuilder modelBuilder) =>
        InitialModel.Build(modelBuilder);
}

using Microsoft.EntityFrameworkCore;
using NotificationService.Core.Domain;
using NotificationService.Infrastructure.Persistence;
using Npgsql;

namespace NotificationService.Api.Notifications;

public static class NotificationEndpoints
{
    public static void MapNotificationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/notifications").WithTags("Notifications");
        group.MapPost("", CreateAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapGet("", ListAsync);
        group.MapGet("/{id:guid}/attempts", AttemptsAsync);
        group.MapPost("/{id:guid}/retry", RetryAsync);
    }

    private static async Task<IResult> CreateAsync(CreateNotificationRequest request, HttpContext http,
        NotificationDbContext db, TimeProvider clock, CancellationToken ct)
    {
        Notification notification;
        try
        {
            if (http.Request.Headers["Idempotency-Key"].Count != 1)
                throw new ArgumentException("Передайте один заголовок Idempotency-Key.");
            notification = NotificationInput.Create(request, http.Request.Headers["Idempotency-Key"].ToString(),
                clock.GetUtcNow());
        }
        catch (ArgumentException ex)
        {
            return Results.Problem(statusCode: 400, title: "Некорректное уведомление", detail: ex.Message);
        }

        var existing = await db.Notifications.AsNoTracking()
            .SingleOrDefaultAsync(n => n.IdempotencyKey == notification.IdempotencyKey, ct);
        if (existing is not null)
            return Replay(existing, notification.RequestHash!);

        db.Notifications.Add(notification);
        db.OutboxMessages.Add(OutboxMessage.For(notification, notification.CreatedAt));
        try
        {
            // EF Core сохраняет обе записи одной транзакцией.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Notifications_IdempotencyKey" })
        {
            db.ChangeTracker.Clear();
            existing = await db.Notifications.AsNoTracking()
                .SingleAsync(n => n.IdempotencyKey == notification.IdempotencyKey, ct);
            return Replay(existing, notification.RequestHash!);
        }
        return Results.Accepted($"/api/notifications/{notification.Id}", NotificationResponse.From(notification));
    }

    private static IResult Replay(Notification existing, string hash) =>
        existing.RequestHash == hash
            ? Results.Accepted($"/api/notifications/{existing.Id}", NotificationResponse.From(existing))
            : Results.Problem(statusCode: 409, title: "Конфликт Idempotency-Key",
                detail: "Этот ключ уже использован с другим содержимым. Для нового уведомления нужен новый ключ.");

    private static async Task<IResult> GetAsync(Guid id, NotificationDbContext db, CancellationToken ct)
    {
        var notification = await db.Notifications.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, ct);
        return notification is null ? Missing() : Results.Ok(NotificationResponse.From(notification));
    }

    private static async Task<IResult> ListAsync(NotificationDbContext db, CancellationToken ct,
        string? status = null, string? recipient = null, int page = 1, int pageSize = 20, Guid? cursor = null)
    {
        if (page < 1 || page > 1_000_000 || pageSize is < 1 or > 100)
            return Results.Problem(statusCode: 400, title: "Некорректная пагинация",
                detail: "page: 1–1000000; pageSize: 1–100.");
        if (cursor.HasValue && page != 1)
            return Results.Problem(statusCode: 400, title: "Нельзя сочетать cursor и page больше 1");
        var query = db.Notifications.AsNoTracking();
        if (status is not null)
        {
            if (!Enum.GetNames<NotificationStatus>().Contains(status, StringComparer.OrdinalIgnoreCase))
                return Results.Problem(statusCode: 400, title: "Неизвестный статус");
            var value = Enum.Parse<NotificationStatus>(status, true);
            query = query.Where(n => n.Status == value);
        }
        if (!string.IsNullOrWhiteSpace(recipient))
        {
            var address = recipient.Trim();
            query = query.Where(n => n.Recipient == address);
        }
        var total = await query.CountAsync(ct);
        if (cursor is Guid cursorId)
        {
            var boundary = await db.Notifications.AsNoTracking().Where(n => n.Id == cursorId)
                .Select(n => new { n.Id, n.CreatedAt }).SingleOrDefaultAsync(ct);
            if (boundary is null)
                return Results.Problem(statusCode: 400, title: "Неизвестный курсор");
            query = query.Where(n => n.CreatedAt < boundary.CreatedAt ||
                n.CreatedAt == boundary.CreatedAt && n.Id.CompareTo(boundary.Id) > 0);
        }
        var items = await query.OrderByDescending(n => n.CreatedAt).ThenBy(n => n.Id)
            .Skip((page - 1) * pageSize).Take(pageSize + 1).ToListAsync(ct);
        Guid? nextCursor = items.Count > pageSize ? items[pageSize - 1].Id : null;
        return Results.Ok(new { items = items.Take(pageSize).Select(NotificationResponse.From), total, page, pageSize, nextCursor });
    }

    private static async Task<IResult> AttemptsAsync(Guid id, NotificationDbContext db, CancellationToken ct,
        int page = 1, int pageSize = 20)
    {
        if (page < 1 || page > 1_000_000 || pageSize is < 1 or > 100)
            return Results.Problem(statusCode: 400, title: "Некорректная пагинация");
        if (!await db.Notifications.AnyAsync(n => n.Id == id, ct))
            return Missing();
        var query = db.DeliveryAttempts.AsNoTracking().Where(a => a.NotificationId == id);
        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(a => a.AttemptNumber).Skip((page - 1) * pageSize)
            .Take(pageSize).ToListAsync(ct);
        return Results.Ok(new { items, total, page, pageSize });
    }

    private static async Task<IResult> RetryAsync(Guid id, NotificationDbContext db, TimeProvider clock, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Сериализует ручной retry с другим retry и обработкой Worker.
        var rows = await db.Notifications
            .FromSqlInterpolated($"""SELECT * FROM "Notifications" WHERE "Id" = {id} FOR UPDATE""")
            .ToListAsync(ct);
        var notification = rows.SingleOrDefault();
        if (notification is null)
            return Missing();
        if (notification.Status != NotificationStatus.Failed)
            return Results.Problem(statusCode: 409, title: "Повтор пока недоступен",
                detail: "Ручной повтор разрешён только для Failed.");
        var now = clock.GetUtcNow();
        notification.RequestRetry(now);
        db.OutboxMessages.Add(OutboxMessage.For(notification, now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Accepted($"/api/notifications/{id}", NotificationResponse.From(notification));
    }

    private static IResult Missing() => Results.Problem(statusCode: 404, title: "Уведомление не найдено");
}

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NotificationService.Infrastructure.Persistence;

namespace NotificationService.Infrastructure;

public static class ServiceRegistration
{
    public static IServiceCollection AddNotificationStorage(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString("Notifications")
            ?? "Host=localhost;Port=5432;Database=notifications;Username=notifications;Password=notifications";
        services.AddDbContext<NotificationDbContext>(options => options.UseNpgsql(connectionString));
        services.AddSingleton(TimeProvider.System);
        services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("postgres", tags: ["ready"]);
        return services;
    }
}

public sealed class DatabaseHealthCheck(IServiceScopeFactory scopeFactory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        try
        {
            await db.Notifications.AsNoTracking().Select(x => x.Id).Take(1).ToListAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL or schema unavailable.", ex);
        }
    }
}

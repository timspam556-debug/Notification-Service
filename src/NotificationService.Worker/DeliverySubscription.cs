using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace NotificationService.Worker;

public sealed class DeliverySubscription : IHealthCheck
{
    private int _active;

    public void SetActive(bool active) => Volatile.Write(ref _active, active ? 1 : 0);

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Volatile.Read(ref _active) == 1
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("RabbitMQ delivery subscription is inactive."));
}

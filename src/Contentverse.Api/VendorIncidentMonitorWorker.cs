using Contentverse.Modules.Licensing;
using Contentverse.Modules.Notifications;
using Microsoft.Extensions.Options;

namespace Contentverse.Api;

public sealed class VendorIncidentMonitorOptions
{
    public bool Enabled { get; set; } = true;
    public int EvaluationIntervalSeconds { get; set; } = 30;
    public int RecoveryWindowSeconds { get; set; } = 60;
    public int MaxEmailAttempts { get; set; } = 5;
    public string? NotificationTenantId { get; set; }
}

public sealed class VendorIncidentMonitorWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<VendorIncidentMonitorOptions> options,
    ILogger<VendorIncidentMonitorWorker> logger) : BackgroundService
{
    private readonly VendorIncidentMonitorOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled) return;
        var interval = TimeSpan.FromSeconds(Math.Clamp(_options.EvaluationIntervalSeconds, 15, 3600));
        var recovery = TimeSpan.FromSeconds(Math.Clamp(_options.RecoveryWindowSeconds, 30, 3600));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var snapshot = await scope.ServiceProvider.GetRequiredService<IVendorServiceHealthSnapshotProvider>()
                    .GetAsync(stoppingToken);
                var notifications = await scope.ServiceProvider.GetRequiredService<IVendorIncidentRepository>()
                    .EvaluateAsync(snapshot, snapshot.GeneratedAt, recovery, stoppingToken);
                await QueueNotificationsAsync(scope.ServiceProvider, notifications, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception) { logger.LogError("Vendor incident monitoring failed with {ErrorType}; evaluation will retry.", exception.GetType().Name); }
            await Task.Delay(interval, stoppingToken);
        }
    }

    private async ValueTask QueueNotificationsAsync(IServiceProvider services,
        IReadOnlyList<VendorIncidentNotification> notifications, CancellationToken cancellationToken)
    {
        if (notifications.Count == 0) return;
        if (string.IsNullOrWhiteSpace(_options.NotificationTenantId))
        {
            logger.LogWarning("{Count} vendor incident notification(s) were recorded but email delivery is not configured. Set VendorAdministration:IncidentMonitoring:NotificationTenantId.", notifications.Count);
            return;
        }
        var recipients = (await services.GetRequiredService<IVendorUserRepository>().ListAsync(cancellationToken))
            .Where(value => value.Status == VendorUserStatus.Active && value.Role is VendorUserRole.Administrator or VendorUserRole.Support)
            .Select(value => value.Email).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (recipients.Length == 0) return;
        var queue = services.GetRequiredService<IEmailNotificationQueue>();
        foreach (var value in notifications)
        {
            var subject = $"[Contentverse] {value.Title}";
            var body = $"Vendor operations incident {value.Kind.ToString().ToLowerInvariant()} at {value.OccurredAt:u}.\n\n" +
                       $"Severity: {value.Severity}\n{value.Detail}\n\n" +
                       $"Open the Vendor Control Center incident: /vendor/incidents/{value.IncidentId:D}\n\n" +
                       "This notification contains operational metadata only; customer content and document metadata are excluded.";
            await queue.EnqueueAsync(new(Guid.NewGuid(), _options.NotificationTenantId, null, "system:vendor-incidents",
                $"vendor-incident:{value.IncidentId:D}:{value.Generation}:{value.Kind.ToString().ToLowerInvariant()}",
                $"vendor-incident:{value.IncidentId:D}", recipients, [], [], subject, body, EmailBodyFormat.PlainText,
                Math.Clamp(_options.MaxEmailAttempts, 1, 20), value.OccurredAt), cancellationToken);
        }
    }
}

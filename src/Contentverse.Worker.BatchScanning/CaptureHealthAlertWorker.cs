using Contentverse.Modules.Audit;
using Contentverse.Modules.Capture;
using Contentverse.Modules.Notifications;
using Microsoft.Extensions.Options;

namespace Contentverse.Worker.BatchScanning;

public sealed class CaptureHealthAlertOptions
{
    public bool Enabled { get; set; } = true;
    public int EvaluationIntervalMinutes { get; set; } = 5;
    public int ReminderHours { get; set; } = 6;
    public int BatchSize { get; set; } = 100;
    public int MaxEmailAttempts { get; set; } = 5;
}

public sealed class CaptureHealthAlertWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<CaptureHealthAlertOptions> options,
    ILogger<CaptureHealthAlertWorker> logger) : BackgroundService
{
    private readonly CaptureHealthAlertOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            logger.LogInformation("Capture health alerts are disabled.");
            return;
        }
        ValidateOptions();
        logger.LogInformation("Capture health alerts started with a {ReminderHours}h reminder interval.",
            _options.ReminderHours);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await EvaluateAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogError("Capture health alert evaluation failed with {ErrorType}.", exception.GetType().Name); }
            await Task.Delay(TimeSpan.FromMinutes(_options.EvaluationIntervalMinutes), stoppingToken);
        }
    }

    internal async ValueTask EvaluateAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CaptureHealthAlertProcessor>()
            .EvaluateAsync(_options, cancellationToken);
    }

    private void ValidateOptions()
    {
        if (_options.EvaluationIntervalMinutes is < 1 or > 1440)
            throw new InvalidOperationException("Capture health evaluation interval must be between 1 and 1,440 minutes.");
        if (_options.ReminderHours is < 1 or > 720)
            throw new InvalidOperationException("Capture health reminder interval must be between 1 and 720 hours.");
        if (_options.BatchSize is < 1 or > 1000)
            throw new InvalidOperationException("Capture health alert batch size must be between 1 and 1,000.");
        if (_options.MaxEmailAttempts is < 1 or > 20)
            throw new InvalidOperationException("Capture health alert email attempts must be between 1 and 20.");
    }
}

public sealed class CaptureHealthAlertProcessor(
    ICaptureHealthAlertRepository repository,
    IEmailNotificationQueue emailQueue,
    IAuditTrail audit,
    ILogger<CaptureHealthAlertProcessor> logger)
{
    public async ValueTask EvaluateAsync(
        CaptureHealthAlertOptions options, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var alerts = await repository.EvaluateAsync(now, TimeSpan.FromHours(options.ReminderHours),
            options.BatchSize, cancellationToken);
        foreach (var alert in alerts)
        {
            await TryAuditAsync(alert, cancellationToken);
            if (alert.Recipients.Count == 0)
            {
                logger.LogWarning(
                    "Capture health alert {Kind} for tenant {TenantId} has no active tenant-administrator email recipient.",
                    alert.Kind, alert.TenantId);
                continue;
            }
            try
            {
                await emailQueue.EnqueueAsync(ToEmail(alert, options.MaxEmailAttempts), cancellationToken);
                logger.LogInformation("Queued capture health alert {Kind} generation {Generation} for tenant {TenantId}.",
                    alert.Kind, alert.Generation, alert.TenantId);
            }
            catch (Exception exception)
            {
                logger.LogError(
                    "Could not queue capture health alert {Kind} generation {Generation} for tenant {TenantId}; {ErrorType}.",
                    alert.Kind, alert.Generation, alert.TenantId, exception.GetType().Name);
            }
        }
    }

    private static QueueEmailNotificationCommand ToEmail(CaptureHealthAlertEvent alert, int maxAttempts)
    {
        var resolved = alert.Kind == CaptureHealthAlertKind.Resolved;
        var subject = resolved
            ? "[Contentverse] Capture operations recovered"
            : "[Contentverse] Capture operations require attention";
        var body = resolved
            ? $"Capture operations for tenant {alert.TenantId} returned to a healthy state at {alert.OccurredAt:u}.\n\nNo document names, file names, or index values are included in this notification."
            : $"Capture operations for tenant {alert.TenantId} require attention.\n\n" +
              $"Cleanup failures: {alert.CleanupFailureCount}\n" +
              $"Stale processing sessions: {alert.StaleProcessingCount}\n" +
              $"Overdue intake sessions: {alert.OverdueOpenCount}\n" +
              $"Watched-folder errors: {alert.WatchErrorCount}\n\n" +
              "Open Capture & Scan to review operational health. No document names, file names, or index values are included in this notification.";
        return new(Guid.NewGuid(), alert.TenantId, null, "system:capture-health",
            $"capture-health:{alert.TenantId}:{alert.Generation}:{alert.Kind.ToString().ToLowerInvariant()}",
            $"capture-health:{alert.TenantId}", alert.Recipients, [], [], subject, body,
            EmailBodyFormat.PlainText, maxAttempts, alert.OccurredAt);
    }

    private async ValueTask TryAuditAsync(CaptureHealthAlertEvent alert, CancellationToken cancellationToken)
    {
        try
        {
            await audit.AppendAsync(new(Guid.NewGuid(), alert.TenantId, null,
                alert.Kind == CaptureHealthAlertKind.Resolved
                    ? AuditAction.CaptureHealthAlertResolved : AuditAction.CaptureHealthAlertRaised,
                "CaptureOperations", alert.TenantId, true, null,
                new Dictionary<string, string>
                {
                    ["kind"] = alert.Kind.ToString(),
                    ["generation"] = alert.Generation.ToString(),
                    ["cleanupFailures"] = alert.CleanupFailureCount.ToString(),
                    ["staleProcessing"] = alert.StaleProcessingCount.ToString(),
                    ["overdueOpen"] = alert.OverdueOpenCount.ToString(),
                    ["watchErrors"] = alert.WatchErrorCount.ToString(),
                    ["recipientCount"] = alert.Recipients.Count.ToString()
                }, alert.OccurredAt), cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogError("Could not append capture health alert audit for tenant {TenantId}; {ErrorType}.",
                alert.TenantId, exception.GetType().Name);
        }
    }
}

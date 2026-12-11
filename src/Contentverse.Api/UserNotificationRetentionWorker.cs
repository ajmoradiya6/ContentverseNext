using Contentverse.Modules.Notifications;

namespace Contentverse.Api;

internal sealed record UserNotificationRetentionOptions(
    bool Enabled,
    TimeSpan SweepInterval,
    TimeSpan DismissedRetention,
    TimeSpan ResolvedRetention,
    int BatchSize);

internal sealed class UserNotificationRetentionWorker(
    IServiceScopeFactory scopeFactory,
    UserNotificationRetentionOptions options,
    ILogger<UserNotificationRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            logger.LogInformation("User notification retention cleanup is disabled.");
            return;
        }

        if (options.SweepInterval < TimeSpan.FromMinutes(5)
            || options.DismissedRetention < TimeSpan.FromDays(1)
            || options.ResolvedRetention < TimeSpan.FromDays(1)
            || options.BatchSize is < 1 or > 10_000)
            throw new InvalidOperationException("User notification retention settings are outside their safe range.");

        await SweepAsync(stoppingToken);
        using var timer = new PeriodicTimer(options.SweepInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await SweepAsync(stoppingToken);
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IUserNotificationRepository>();
            var now = DateTimeOffset.UtcNow;
            var removed = await repository.PurgeExpiredAsync(
                now.Subtract(options.DismissedRetention),
                now.Subtract(options.ResolvedRetention),
                options.BatchSize,
                cancellationToken);
            if (removed > 0)
                logger.LogInformation("Removed {NotificationCount} expired user notifications.", removed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError("User notification retention cleanup failed with {ErrorType}.",
                exception.GetType().Name);
        }
    }
}

using Contentverse.Infrastructure.PostgreSql;

namespace Contentverse.Worker.Notification;

public sealed class PostgreSqlConfigurationChangeListener(
    PostgreSqlConfigurationChangeSubscription subscription,
    ILogger<PostgreSqlConfigurationChangeListener> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                logger.LogInformation("Notification worker is listening for configuration changes.");
                await subscription.ListenAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError("Configuration change listener disconnected with {ErrorType}; reconnecting.",
                    exception.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

}

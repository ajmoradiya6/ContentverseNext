using Contentverse.Contracts.Services;

namespace Contentverse.Worker.TextExtraction;

public sealed class WorkerLoop(
    IWorkerCapabilityProvider capabilityProvider,
    ILogger<WorkerLoop> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var capability = capabilityProvider.GetCapability();

        logger.LogInformation(
            "{ServiceName} started. Supported jobs: {SupportedJobTypes}",
            capability.ServiceName,
            string.Join(", ", capability.SupportedJobTypes.Select(jobType => jobType.ToString())));

        while (!stoppingToken.IsCancellationRequested)
        {
            logger.LogDebug("{ServiceName} waiting for jobs.", capability.ServiceName);
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }
}

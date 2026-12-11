using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Queues;
using Contentverse.Contracts.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Contentverse.Worker.Common;

public sealed class QueuedDocumentWorker(
    IWorkerCapabilityProvider capabilityProvider,
    IServiceScopeFactory scopeFactory,
    ILogger<QueuedDocumentWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var capability = capabilityProvider.GetCapability();
        logger.LogInformation("{ServiceName} started. Supported jobs: {SupportedJobTypes}", capability.ServiceName,
            string.Join(", ", capability.SupportedJobTypes));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var queue = scope.ServiceProvider.GetRequiredService<IDocumentJobQueue>();
                var processor = scope.ServiceProvider.GetRequiredService<IDocumentJobProcessor>();
                var job = await queue.DequeueAsync(capability.SupportedJobTypes, stoppingToken);
                if (job is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                    continue;
                }

                DocumentProcessingResult result;
                using var processing = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var renewal = RenewLeaseUntilCompletedAsync(queue, job, processing, stoppingToken);
                try
                {
                    result = await processor.ProcessAsync(job, processing.Token);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogError("Job {JobId} failed in {ServiceName} with {ErrorType}.",
                        job.JobId, capability.ServiceName, exception.GetType().Name);
                    result = new DocumentProcessingResult(job.JobId, job.TenantId, job.JobType, false,
                        "Processor threw an exception.", null, "ProcessorException",
                        "The document processor failed.", DateTimeOffset.UtcNow);
                }
                finally
                {
                    await processing.CancelAsync();
                    await renewal;
                }

                await queue.CompleteAsync(result with
                {
                    LeaseId = job.LeaseId,
                    Attempt = job.Attempt
                }, stoppingToken);
                logger.LogInformation("Job {JobId} completed in {ServiceName} with status {Succeeded}.",
                    job.JobId, capability.ServiceName, result.Succeeded);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError("Document worker loop failed with {ErrorType}; polling will resume.",
                    exception.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private static async Task RenewLeaseUntilCompletedAsync(
        IDocumentJobQueue queue, DocumentProcessingJob job, CancellationTokenSource processing,
        CancellationToken stoppingToken)
    {
        if (job.LeaseId is not Guid leaseId)
        {
            await processing.CancelAsync();
            return;
        }
        try
        {
            while (!processing.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), processing.Token);
                if (!await queue.RenewLeaseAsync(
                        job.TenantId, job.JobId, leaseId, job.Attempt, processing.Token))
                {
                    await processing.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (processing.IsCancellationRequested || stoppingToken.IsCancellationRequested)
        {
            // Normal processor completion or host shutdown stops the heartbeat.
        }
        catch
        {
            await processing.CancelAsync();
            throw;
        }
    }
}

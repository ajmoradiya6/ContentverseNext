using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Queues;
using Contentverse.Contracts.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Contentverse.Modules.Audit;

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
                var audit = scope.ServiceProvider.GetRequiredService<IAuditTrail>();
                var job = await queue.DequeueAsync(capability.SupportedJobTypes, stoppingToken);
                if (job is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                    continue;
                }

                DocumentProcessingResult result;
                try
                {
                    result = await processor.ProcessAsync(job, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Job {JobId} failed in {ServiceName}.", job.JobId, capability.ServiceName);
                    result = new DocumentProcessingResult(job.JobId, job.TenantId, job.JobType, false,
                        "Processor threw an exception.", null, "ProcessorException", exception.Message, DateTimeOffset.UtcNow);
                }

                await queue.CompleteAsync(result, stoppingToken);
                await audit.AppendAsync(new AuditEvent(
                    Guid.NewGuid(), result.TenantId, job.RequestedByUserId, AuditAction.DocumentJobCompleted,
                    "DocumentProcessingJob", result.JobId.ToString(), result.Succeeded, result.ErrorMessage,
                    new Dictionary<string, string>
                    {
                        ["jobType"] = result.JobType.ToString(),
                        ["errorCode"] = result.ErrorCode ?? string.Empty
                    }, result.CompletedAt), stoppingToken);
                logger.LogInformation("Job {JobId} completed in {ServiceName} with status {Succeeded}.",
                    job.JobId, capability.ServiceName, result.Succeeded);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Document worker loop failed; polling will resume.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}

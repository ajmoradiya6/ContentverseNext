using Contentverse.Modules.Workflows;

namespace Contentverse.Worker.Workflow;

public sealed record WorkflowWorkerOptions(
    string WorkerId, TimeSpan PollInterval, int BatchSize, string PublicBaseUrl);

public sealed class WorkflowWorker(
    IServiceScopeFactory scopeFactory,
    WorkflowWorkerOptions options,
    ILogger<WorkflowWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Workflow worker {WorkerId} started.", options.WorkerId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var runtime = scope.ServiceProvider.GetRequiredService<IWorkflowRuntimeRepository>();
                var result = await runtime.ProcessDueActionsAsync(options.WorkerId, options.BatchSize, stoppingToken);
                var workflowWork = scope.ServiceProvider.GetRequiredService<IUnifiedDocumentWorkflowRepository>();
                var projections = await workflowWork.ProcessProjectionEventsAsync(
                    options.WorkerId, options.BatchSize, stoppingToken);
                var communications = await workflowWork.ProcessCommunicationDeliveriesAsync(
                    options.WorkerId, options.PublicBaseUrl, options.BatchSize, stoppingToken);
                var externalRequests = await workflowWork.ProcessExternalRequestsAsync(
                    options.BatchSize, stoppingToken);
                if (result.Failed > 0 || result.Claimed == 0 && projections.Claimed == 0
                    && communications.Reconciled + communications.Queued + communications.Failed == 0
                    && externalRequests.Expired + externalRequests.NoResponse
                        + externalRequests.RemindersQueued + externalRequests.DeliveryFailed == 0)
                    await Task.Delay(options.PollInterval, stoppingToken);
                if (result.Claimed > 0) logger.LogInformation(
                    "Workflow worker completed {Completed}/{Claimed} actions; {Failed} failed.",
                    result.Completed, result.Claimed, result.Failed);
                if (projections.Claimed > 0) logger.LogInformation(
                    "Workflow worker rebuilt {Completed}/{Claimed} search projections; {Failed} retrying and {DeadLettered} dead-lettered.",
                    projections.Completed, projections.Claimed, projections.Failed, projections.DeadLettered);
                if (externalRequests.Expired + externalRequests.NoResponse
                    + externalRequests.RemindersQueued + externalRequests.DeliveryFailed > 0)
                    logger.LogInformation(
                        "Workflow worker processed external requests: {Expired} expired, {NoResponse} no response, {Reminders} reminders, {DeliveryFailed} delivery failed.",
                        externalRequests.Expired, externalRequests.NoResponse,
                        externalRequests.RemindersQueued, externalRequests.DeliveryFailed);
                if (communications.Reconciled + communications.Queued + communications.Failed > 0)
                    logger.LogInformation(
                        "Workflow worker processed communications: {Queued} queued, {Reconciled} reconciled, {Failed} dead-lettered.",
                        communications.Queued, communications.Reconciled, communications.Failed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError("Workflow worker polling failed with {ErrorType}.",
                    exception.GetType().Name);
                await Task.Delay(options.PollInterval, stoppingToken);
            }
        }
    }
}

using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Workflows;

namespace Contentverse.Worker.Integration;

public sealed class HubSpotWebhookWorker(
    IServiceScopeFactory scopeFactory, HubSpotWorkerOptions options,
    ILogger<HubSpotWebhookWorker> logger) : BackgroundService
{
    private readonly string _workerId = $"{Environment.MachineName}:{Environment.ProcessId}:hubspot-webhooks";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("HubSpot webhook worker {WorkerId} started.", _workerId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var events = scope.ServiceProvider.GetRequiredService<IHubSpotWebhookEventRepository>();
                var value = await events.ClaimDueAsync(_workerId, TimeSpan.FromMinutes(options.LeaseMinutes),
                    DateTimeOffset.UtcNow, stoppingToken);
                if (value is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), stoppingToken);
                    continue;
                }
                await ProcessAsync(scope.ServiceProvider, events, value, _workerId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                logger.LogError("HubSpot webhook polling failed with {ErrorType}.",
                    IntegrationFailure.ErrorType(exception));
                await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), stoppingToken);
            }
        }
    }

    private static async ValueTask ProcessAsync(IServiceProvider services, IHubSpotWebhookEventRepository events,
        HubSpotWebhookEvent value, string workerId, CancellationToken ct)
    {
        try
        {
            var connection = await services.GetRequiredService<IIntegrationConnectionRepository>()
                .FindAsync(value.TenantId, value.ConnectionId, ct)
                ?? throw new InvalidOperationException("HubSpot connection no longer exists.");
            if (connection.Status != IntegrationConnectionStatus.Active ||
                HubSpotSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null ||
                !settings.StartAssignedWorkflow)
                throw new InvalidOperationException("HubSpot workflow automation is inactive.");
            var expected = value.RecordType == "Deal" ? settings.DealTriggerProperty : settings.TicketTriggerProperty;
            if (!string.Equals(value.PropertyName, expected, StringComparison.OrdinalIgnoreCase))
            {
                await events.MarkCompletedAsync(value.TenantId, value.WebhookEventId, workerId, value.Attempt,
                    DateTimeOffset.UtcNow, ct);
                return;
            }
            var linked = await services.GetRequiredService<IHubSpotDocumentLinkRepository>()
                .ListForRecordAsync(value.TenantId, value.ConnectionId, value.RecordType, value.RecordId, ct);
            var documents = services.GetRequiredService<IDocumentRepository>();
            var workflows = services.GetRequiredService<IWorkflowRuntimeRepository>();
            var audit = services.GetRequiredService<IAuditTrail>();
            foreach (var link in linked.GroupBy(item => item.DocumentId).Select(group => group.First()))
            {
                var document = await documents.FindByIdAsync(value.TenantId, link.DocumentId, ct);
                if (document?.RoomId is not Guid roomId || document.DocumentTypeId is not Guid documentTypeId) continue;
                var eligibility = await workflows.FindStartEligibilityAsync(value.TenantId, link.DocumentId, ct);
                if (eligibility is null || eligibility.HasStarted) continue;
                var instance = await workflows.StartForDocumentAsync(new(value.TenantId, roomId, link.DocumentId,
                    document.Name, documentTypeId, $"hubspot:{value.ConnectionId:D}", WorkflowStartSource.Manual), ct);
                if (instance is null) continue;
                await audit.AppendAsync(new(Guid.NewGuid(), value.TenantId, "hubspot",
                    AuditAction.HubSpotWorkflowTriggered, "WorkflowInstance", instance.WorkflowInstanceId.ToString(),
                    true, null, new Dictionary<string, string>
                    {
                        ["documentId"] = link.DocumentId.ToString(), ["recordType"] = value.RecordType,
                        ["hasRecordId"] = "True", ["propertyName"] = value.PropertyName ?? string.Empty,
                        ["webhookEventId"] = value.WebhookEventId.ToString()
                    }, DateTimeOffset.UtcNow), ct);
            }
            await events.MarkCompletedAsync(value.TenantId, value.WebhookEventId, workerId, value.Attempt,
                DateTimeOffset.UtcNow, ct);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or WorkflowRuntimeException)
        {
            var terminal = value.Attempt >= value.MaximumAttempts;
            await events.ScheduleRetryAsync(value.TenantId, value.WebhookEventId, workerId, value.Attempt,
                "HubSpotWebhookProcessingFailed",
                IntegrationFailure.SafeDetail("HubSpot webhook processing", exception),
                DateTimeOffset.UtcNow + IntegrationRetryPolicy.DelayForAttempt(value.Attempt), terminal, ct);
        }
    }
}

using System.Net.Http.Headers;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Notifications;

namespace Contentverse.Worker.Integration;

public sealed record MicrosoftTeamsWorkerOptions(
    string WorkerId, TimeSpan PollInterval, TimeSpan LeaseDuration, IReadOnlyList<string> AllowedHosts)
{
    public static MicrosoftTeamsWorkerOptions From(IConfiguration configuration) => new(
        $"{Environment.MachineName}:{Environment.ProcessId}:microsoft-teams",
        TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("MicrosoftTeamsWorker:PollIntervalSeconds", 5), 1, 300)),
        TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("MicrosoftTeamsWorker:LeaseMinutes", 5), 1, 30)),
        configuration.GetSection("MicrosoftTeamsWorker:AllowedHosts").Get<string[]>() ?? []);
}

public sealed class MicrosoftTeamsNotificationWorker(
    IServiceScopeFactory scopes,
    IHttpClientFactory clients,
    MicrosoftTeamsWorkerOptions options,
    ILogger<MicrosoftTeamsNotificationWorker> logger) : BackgroundService
{
    public const string HttpClientName = "MicrosoftTeamsWorkflowDelivery";
    private const string ProviderCode = MicrosoftTeamsSettings.ProviderCode;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        logger.LogInformation("Microsoft Teams notification worker {WorkerId} started.", options.WorkerId);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>();
                var connection = await repository.ClaimDueAsync(ProviderCode, options.WorkerId,
                    options.LeaseDuration, DateTimeOffset.UtcNow, ct);
                if (connection is null)
                {
                    await Task.Delay(options.PollInterval, ct);
                    continue;
                }
                await ProcessAsync(scope.ServiceProvider, connection, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception exception)
            {
                logger.LogError("Microsoft Teams worker loop failed with {ErrorType}.",
                    IntegrationFailure.ErrorType(exception));
                await Task.Delay(options.PollInterval, ct);
            }
        }
    }

    private async ValueTask ProcessAsync(IServiceProvider services, IntegrationConnection connection, CancellationToken ct)
    {
        var repository = services.GetRequiredService<IIntegrationConnectionRepository>();
        var executions = services.GetRequiredService<IIntegrationExecutionRepository>();
        var auditReader = services.GetRequiredService<IAuditTrailReader>();
        var audit = services.GetRequiredService<IAuditTrail>();
        var executionId = Guid.NewGuid();
        var attempt = connection.FailureCount + 1;
        var trigger = connection.FailureCount > 0 ? IntegrationExecutionTrigger.Retry : IntegrationExecutionTrigger.Schedule;
        var startedAt = DateTimeOffset.UtcNow;
        await executions.StartAsync(new(executionId, connection.TenantId, ProviderCode, "IntegrationConnection",
            connection.ConnectionId, trigger, attempt, IntegrationRetryPolicy.DefaultMaximumAttempts,
            options.WorkerId, startedAt), ct);

        var discovered = 0;
        var succeeded = 0;
        var skipped = 0;
        var failed = 0;
        var cursor = ParseCursor(connection.ContinuationCursor, connection.CreatedAt);
        try
        {
            var errors = MicrosoftTeamsSettings.Validate(connection.Settings, out var settings);
            if (errors.Count > 0 || settings is null)
                throw new TeamsDeliveryException("SettingsInvalid", string.Join(' ', errors));
            var secret = connection.SecretReference is null ? null
                : await services.GetRequiredService<ISecretValueResolver>()
                    .ResolveAsync(connection.TenantId, connection.SecretReference, ct);
            if (string.IsNullOrWhiteSpace(secret))
                throw new TeamsDeliveryException("CredentialUnavailable", "Microsoft Teams managed credential is unavailable.");
            var credential = MicrosoftTeamsCredential.Parse(secret);
            ValidateEndpoint(credential.WorkflowWebhookUrl);

            var eventTypes = settings.EventTypes.Append(AuditAction.TeamsDocumentShareRequested)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var events = await auditReader.ListAfterAsync(connection.TenantId, cursor.OccurredAt,
                cursor.AuditEventId, eventTypes, settings.MaximumEventsPerRun, ct);
            discovered = events.Count;
            foreach (var value in events)
            {
                var fingerprint = value.AuditEventId.ToString("N");
                var itemId = Guid.NewGuid();
                var itemStartedAt = DateTimeOffset.UtcNow;
                if (value.Action == AuditAction.TeamsDocumentShareRequested &&
                    (!value.Metadata.TryGetValue("connectionId", out var requestedConnection) ||
                     !requestedConnection.Equals(connection.ConnectionId.ToString(), StringComparison.OrdinalIgnoreCase)))
                {
                    skipped++;
                    await executions.RecordItemAsync(Item(itemId, executionId, connection, value, fingerprint,
                        IntegrationExecutionItemStatus.Skipped, null, null, itemStartedAt), ct);
                    cursor = new(value.OccurredAt, value.AuditEventId);
                    continue;
                }
                if (await executions.HasSucceededItemAsync(connection.TenantId, ProviderCode,
                    connection.ConnectionId, fingerprint, ct))
                {
                    skipped++;
                    await executions.RecordItemAsync(Item(itemId, executionId, connection, value, fingerprint,
                        IntegrationExecutionItemStatus.Skipped, null, null, itemStartedAt), ct);
                    cursor = new(value.OccurredAt, value.AuditEventId);
                    continue;
                }

                await executions.RecordItemAsync(Item(itemId, executionId, connection, value, fingerprint,
                    IntegrationExecutionItemStatus.Processing, null, null, itemStartedAt, false), ct);
                try
                {
                    await DeliverAsync(settings, credential, value, ct);
                    succeeded++;
                    await executions.RecordItemAsync(Item(itemId, executionId, connection, value, fingerprint,
                        IntegrationExecutionItemStatus.Succeeded, null, null, itemStartedAt), ct);
                    await audit.AppendAsync(new AuditEvent(Guid.NewGuid(), connection.TenantId, connection.UpdatedBy,
                        AuditAction.TeamsNotificationDelivered, value.EntityType, value.EntityId, true, null,
                        new Dictionary<string, string>
                        {
                            ["connectionId"] = connection.ConnectionId.ToString(),
                            ["sourceEventId"] = value.AuditEventId.ToString(),
                            ["sourceAction"] = value.Action
                        }, DateTimeOffset.UtcNow), ct);
                    cursor = new(value.OccurredAt, value.AuditEventId);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failed++;
                    await executions.RecordItemAsync(Item(itemId, executionId, connection, value, fingerprint,
                        IntegrationExecutionItemStatus.Failed, Code(exception),
                        IntegrationFailure.SafeDetail("Microsoft Teams delivery", exception), itemStartedAt), ct);
                    throw;
                }
            }

            var completedAt = DateTimeOffset.UtcNow;
            var encodedCursor = EncodeCursor(cursor);
            var hasMore = events.Count == settings.MaximumEventsPerRun;
            await executions.CompleteAsync(new(executionId, connection.TenantId, IntegrationExecutionStatus.Succeeded,
                discovered, succeeded, skipped, 0, encodedCursor, null, null, null, completedAt), ct);
            await repository.CompleteRunAsync(connection.TenantId, connection.ConnectionId, options.WorkerId, executionId, true,
                hasMore, encodedCursor, null, hasMore ? completedAt : completedAt.AddMinutes(settings.DeliveryIntervalMinutes), ct);
            await audit.AppendAsync(Event(connection, executionId, AuditAction.IntegrationExecutionCompleted, true,
                null, discovered, succeeded, skipped, 0), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            failed = Math.Max(failed, 1);
            var safeDetail = IntegrationFailure.SafeDetail("Microsoft Teams delivery", exception);
            var completedAt = DateTimeOffset.UtcNow;
            var deadLettered = attempt >= IntegrationRetryPolicy.DefaultMaximumAttempts;
            var nextRetry = deadLettered ? (DateTimeOffset?)null
                : completedAt.Add(IntegrationRetryPolicy.DelayForAttempt(attempt));
            var encodedCursor = EncodeCursor(cursor);
            await executions.CompleteAsync(new(executionId, connection.TenantId,
                deadLettered ? IntegrationExecutionStatus.DeadLettered : IntegrationExecutionStatus.RetryScheduled,
                discovered, succeeded, skipped, failed, encodedCursor, Code(exception), safeDetail,
                nextRetry, completedAt), ct);
            await repository.CompleteRunAsync(connection.TenantId, connection.ConnectionId, options.WorkerId, executionId, false,
                false, encodedCursor, safeDetail, nextRetry ?? completedAt.AddHours(24), ct);
            await audit.AppendAsync(Event(connection, executionId, AuditAction.IntegrationExecutionFailed, false,
                safeDetail, discovered, succeeded, skipped, failed), ct);
        }
    }

    private async ValueTask DeliverAsync(MicrosoftTeamsSettings settings, MicrosoftTeamsCredential credential,
        AuditEventRecord value, CancellationToken ct)
    {
        var documentUrl = DocumentUrl(settings.ContentverseBaseUri, value);
        var title = value.Action == AuditAction.TeamsDocumentShareRequested
            ? "Document shared from Contentverse"
            : WorkflowTitle(value.Action);
        var card = new
        {
            type = "message",
            attachments = new[]
            {
                new
                {
                    contentType = "application/vnd.microsoft.card.adaptive",
                    contentUrl = (string?)null,
                    content = new
                    {
                        schema = "http://adaptivecards.io/schemas/adaptive-card.json",
                        type = "AdaptiveCard",
                        version = "1.5",
                        body = new object[]
                        {
                            new { type = "TextBlock", text = title, weight = "Bolder", size = "Medium", wrap = true },
                            new { type = "TextBlock", text = "Open Contentverse to view the governed document and current workflow state.", wrap = true },
                            new { type = "FactSet", facts = new[]
                            {
                                new { title = "Activity", value = Friendly(value.Action) },
                                new { title = "Occurred", value = value.OccurredAt.ToUniversalTime().ToString("u") }
                            }}
                        },
                        actions = documentUrl is null ? Array.Empty<object>() : new object[]
                        {
                            new { type = "Action.OpenUrl", title = "Open in Contentverse", url = documentUrl }
                        }
                    }
                }
            }
        };
        var payload = JsonSerializer.SerializeToUtf8Bytes(card);
        using var request = new HttpRequestMessage(HttpMethod.Post, credential.WorkflowWebhookUrl)
        {
            Content = new ByteArrayContent(payload)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("X-Contentverse-Delivery", value.AuditEventId.ToString());
        using var response = await clients.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new TeamsDeliveryException("TeamsWebhookRejected",
                $"Microsoft Teams Workflow returned HTTP {(int)response.StatusCode}.");
    }

    private void ValidateEndpoint(string value)
    {
        var uri = new Uri(value);
        if (!options.AllowedHosts.Any(pattern => pattern.StartsWith("*.", StringComparison.Ordinal)
                ? uri.Host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase) && uri.Host.Length > pattern.Length - 1
                : uri.Host.Equals(pattern, StringComparison.OrdinalIgnoreCase)))
            throw new TeamsDeliveryException("TeamsWebhookHostNotAllowed",
                "Microsoft Teams Workflow webhook host is not allow-listed.");
    }

    private static string? DocumentUrl(string baseUri, AuditEventRecord value)
    {
        var id = value.EntityType.Equals("Document", StringComparison.OrdinalIgnoreCase) ? value.EntityId
            : value.Metadata.GetValueOrDefault("documentId");
        return Guid.TryParse(id, out var documentId) ? $"{baseUri}/viewer/{documentId:D}" : null;
    }

    private static string WorkflowTitle(string action) => action switch
    {
        "workflow.instance_started" => "Contentverse workflow started",
        "workflow.task_completed" => "Contentverse workflow task completed",
        "workflow.task_reassigned" => "Contentverse workflow task reassigned",
        "workflow.task_signed" => "Contentverse workflow task signed",
        "workflow.instance_terminated" => "Contentverse workflow completed",
        "workflow.instance_cancelled" => "Contentverse workflow cancelled",
        _ => "Contentverse workflow activity"
    };

    private static string Friendly(string value) => string.Join(' ', value.Split('.', '_')
        .Select(part => part.Length == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..]));
    private static Cursor ParseCursor(string? value, DateTimeOffset fallback)
    {
        if (value is not null)
        {
            var parts = value.Split(':', 2);
            if (parts.Length == 2 && long.TryParse(parts[0], out var ticks) &&
                Guid.TryParseExact(parts[1], "N", out var id))
                return new(new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }
        return new(fallback.ToUniversalTime(), Guid.Empty);
    }
    private static string EncodeCursor(Cursor value) => $"{value.OccurredAt.UtcDateTime.Ticks}:{value.AuditEventId:N}";
    private static RecordIntegrationExecutionItemCommand Item(Guid itemId, Guid executionId,
        IntegrationConnection connection, AuditEventRecord value, string fingerprint,
        IntegrationExecutionItemStatus status, string? code, string? message, DateTimeOffset startedAt,
        bool completed = true) => new(itemId, executionId, connection.TenantId, ProviderCode,
        connection.ConnectionId, value.AuditEventId.ToString(), fingerprint, status, null, code, message,
        startedAt, completed ? DateTimeOffset.UtcNow : null);
    private static AuditEvent Event(IntegrationConnection connection, Guid executionId, string action,
        bool succeeded, string? error, int discovered, int delivered, int skipped, int failed) =>
        new(Guid.NewGuid(), connection.TenantId, connection.UpdatedBy, action, "IntegrationExecution",
            executionId.ToString(), succeeded, error, new Dictionary<string, string>
            {
                ["provider"] = ProviderCode, ["connectionId"] = connection.ConnectionId.ToString(),
                ["discovered"] = discovered.ToString(), ["delivered"] = delivered.ToString(),
                ["skipped"] = skipped.ToString(), ["failed"] = failed.ToString()
            }, DateTimeOffset.UtcNow);
    private static string Code(Exception value) => value is TeamsDeliveryException known
        ? known.Code : value.GetType().Name;
    private sealed record Cursor(DateTimeOffset OccurredAt, Guid AuditEventId);
    private sealed class TeamsDeliveryException(string code, string message) : InvalidOperationException(message)
    {
        public string Code { get; } = code;
    }
}

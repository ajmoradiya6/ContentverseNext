using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Notifications;

namespace Contentverse.Worker.Integration;

public sealed record PowerAutomateWorkerOptions(
    string WorkerId, TimeSpan PollInterval, TimeSpan LeaseDuration, IReadOnlyList<string> AllowedHosts)
{
    public static PowerAutomateWorkerOptions From(IConfiguration configuration) => new(
        $"{Environment.MachineName}:{Environment.ProcessId}:power-automate",
        TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("PowerAutomateWorker:PollIntervalSeconds", 5), 1, 300)),
        TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("PowerAutomateWorker:LeaseMinutes", 5), 1, 30)),
        configuration.GetSection("PowerAutomateWorker:AllowedHosts").Get<string[]>() ?? []);
}

public sealed class PowerAutomateExecutionWorker(
    IServiceScopeFactory scopes,
    IHttpClientFactory clients,
    PowerAutomateWorkerOptions options,
    ILogger<PowerAutomateExecutionWorker> logger) : BackgroundService
{
    public const string HttpClientName = "PowerAutomateDelivery";
    private const string ProviderCode = PowerAutomateSettings.ProviderCode;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Power Automate integration worker {WorkerId} started.", options.WorkerId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>();
                var connection = await repository.ClaimDueAsync(ProviderCode, options.WorkerId,
                    options.LeaseDuration, DateTimeOffset.UtcNow, stoppingToken);
                if (connection is null)
                {
                    await Task.Delay(options.PollInterval, stoppingToken);
                    continue;
                }
                await ProcessAsync(scope.ServiceProvider, connection, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                logger.LogError("Power Automate worker loop failed with {ErrorType}.",
                    IntegrationFailure.ErrorType(exception));
                await Task.Delay(options.PollInterval, stoppingToken);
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
            var settingsErrors = PowerAutomateSettings.Validate(connection.Settings, out var settings);
            if (settingsErrors.Count > 0 || settings is null)
                throw new DeliveryException("SettingsInvalid", string.Join(' ', settingsErrors));
            var secret = connection.SecretReference is null ? null
                : await services.GetRequiredService<ISecretValueResolver>()
                    .ResolveAsync(connection.TenantId, connection.SecretReference, ct);
            if (string.IsNullOrWhiteSpace(secret))
                throw new DeliveryException("CredentialUnavailable", "Power Automate managed credential is unavailable.");
            var credential = PowerAutomateCredential.Parse(secret);
            ValidateEndpoint(credential.WebhookUrl);

            var events = await auditReader.ListAfterAsync(connection.TenantId, cursor.OccurredAt,
                cursor.AuditEventId, settings.EventTypes, settings.MaximumEventsPerRun, ct);
            discovered = events.Count;
            foreach (var value in events)
            {
                var fingerprint = value.AuditEventId.ToString("N");
                var itemId = Guid.NewGuid();
                var itemStartedAt = DateTimeOffset.UtcNow;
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
                    await DeliverAsync(connection, settings, credential, value, ct);
                    succeeded++;
                    await executions.RecordItemAsync(Item(itemId, executionId, connection, value, fingerprint,
                        IntegrationExecutionItemStatus.Succeeded, null, null, itemStartedAt), ct);
                    cursor = new(value.OccurredAt, value.AuditEventId);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failed++;
                    await executions.RecordItemAsync(Item(itemId, executionId, connection, value, fingerprint,
                        IntegrationExecutionItemStatus.Failed, Code(exception),
                        IntegrationFailure.SafeDetail("Power Automate delivery", exception), itemStartedAt), ct);
                    throw;
                }
            }

            var hasMore = events.Count == settings.MaximumEventsPerRun;
            var completedAt = DateTimeOffset.UtcNow;
            var encodedCursor = EncodeCursor(cursor);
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
            var safeDetail = IntegrationFailure.SafeDetail("Power Automate delivery", exception);
            var completedAt = DateTimeOffset.UtcNow;
            var deadLettered = attempt >= IntegrationRetryPolicy.DefaultMaximumAttempts;
            var nextRetry = deadLettered ? (DateTimeOffset?)null : completedAt.Add(IntegrationRetryPolicy.DelayForAttempt(attempt));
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

    private async ValueTask DeliverAsync(IntegrationConnection connection, PowerAutomateSettings settings,
        PowerAutomateCredential credential, AuditEventRecord value, CancellationToken ct)
    {
        var deliveryId = Guid.NewGuid();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            specVersion = "1.0", id = value.AuditEventId, type = value.Action,
            source = $"contentverse/tenants/{connection.TenantId}",
            subject = $"{value.EntityType}/{value.EntityId}", time = value.OccurredAt.ToUniversalTime(),
            data = new
            {
                tenantId = connection.TenantId, connectionId = connection.ConnectionId,
                entityType = value.EntityType, entityId = value.EntityId, actorUserId = value.UserId,
                metadata = settings.IncludeMetadata ? value.Metadata : null,
                contentverseUrl = DocumentUrl(settings.ContentverseBaseUri, value)
            }
        });
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var signed = new byte[prefix.Length + payload.Length];
        prefix.CopyTo(signed, 0);
        payload.CopyTo(signed, prefix.Length);
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(credential.SignatureSecret), signed));
        using var request = new HttpRequestMessage(HttpMethod.Post, credential.WebhookUrl)
        {
            Content = new ByteArrayContent(payload)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("X-Contentverse-Delivery", deliveryId.ToString());
        request.Headers.TryAddWithoutValidation("X-Contentverse-Timestamp", timestamp);
        request.Headers.TryAddWithoutValidation("X-Contentverse-Signature", $"sha256={signature}");
        request.Headers.TryAddWithoutValidation("X-Contentverse-Event", value.Action);
        using var response = await clients.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new DeliveryException("WebhookRejected", $"Power Automate trigger returned HTTP {(int)response.StatusCode}.");
    }

    private void ValidateEndpoint(string value)
    {
        var uri = new Uri(value);
        if (!options.AllowedHosts.Any(pattern => pattern.StartsWith("*.", StringComparison.Ordinal)
                ? uri.Host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase) && uri.Host.Length > pattern.Length - 1
                : uri.Host.Equals(pattern, StringComparison.OrdinalIgnoreCase)))
            throw new DeliveryException("WebhookHostNotAllowed", "Power Automate webhook host is not allow-listed.");
    }

    private static string? DocumentUrl(string? baseUri, AuditEventRecord value)
    {
        if (baseUri is null) return null;
        var id = value.EntityType.Equals("Document", StringComparison.OrdinalIgnoreCase) ? value.EntityId
            : value.Metadata.GetValueOrDefault("documentId");
        return Guid.TryParse(id, out var documentId) ? $"{baseUri}/documents/{documentId}" : null;
    }

    private static Cursor ParseCursor(string? value, DateTimeOffset fallback)
    {
        if (value is not null)
        {
            var parts = value.Split(':', 2);
            if (parts.Length == 2 && long.TryParse(parts[0], out var ticks) && Guid.TryParseExact(parts[1], "N", out var id))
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
    private static string Code(Exception value) => value is DeliveryException known ? known.Code : value.GetType().Name;
    private sealed record Cursor(DateTimeOffset OccurredAt, Guid AuditEventId);
    private sealed class DeliveryException(string code, string message) : InvalidOperationException(message)
    {
        public string Code { get; } = code;
    }
}

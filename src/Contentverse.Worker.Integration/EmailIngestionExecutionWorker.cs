using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Queues;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Capture;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Workflows;

namespace Contentverse.Worker.Integration;

public sealed class EmailIngestionExecutionWorker(
    IServiceScopeFactory scopeFactory,
    IHttpClientFactory httpClientFactory,
    EmailIngestionWorkerOptions options,
    ILogger<EmailIngestionExecutionWorker> logger) : BackgroundService
{
    public const string HttpClientName = "MicrosoftGraphEmailIngestion";
    private const string ProviderCode = EmailIngestionSettings.ProviderCode;
    private readonly string _workerId = $"{Environment.MachineName}:{Environment.ProcessId}:email-ingestion";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Microsoft 365 email ingestion worker {WorkerId} started.", _workerId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var connections = scope.ServiceProvider.GetRequiredService<IIntegrationConnectionRepository>();
                var connection = await connections.ClaimDueAsync(ProviderCode, _workerId,
                    TimeSpan.FromMinutes(options.LeaseMinutes), DateTimeOffset.UtcNow, stoppingToken);
                if (connection is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), stoppingToken);
                    continue;
                }
                await ExecuteConnectionAsync(scope.ServiceProvider, connection, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                logger.LogError("Email ingestion polling failed with {ErrorType}.",
                    IntegrationFailure.ErrorType(exception));
                await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), stoppingToken);
            }
        }
    }

    private async ValueTask ExecuteConnectionAsync(
        IServiceProvider services, IntegrationConnection connection, CancellationToken ct)
    {
        var connections = services.GetRequiredService<IIntegrationConnectionRepository>();
        var executions = services.GetRequiredService<IIntegrationExecutionRepository>();
        var audit = services.GetRequiredService<IAuditTrail>();
        var attempt = Math.Max(1, connection.FailureCount + 1);
        var trigger = connection.FailureCount > 0
            ? IntegrationExecutionTrigger.Retry : IntegrationExecutionTrigger.Schedule;
        var executionId = Guid.NewGuid();
        var startedAt = DateTimeOffset.UtcNow;
        await executions.StartAsync(new(executionId, connection.TenantId, ProviderCode,
            "IntegrationConnection", connection.ConnectionId, trigger, attempt,
            IntegrationRetryPolicy.DefaultMaximumAttempts, _workerId, startedAt), ct);
        await audit.AppendAsync(Event(connection, executionId, AuditAction.IntegrationExecutionStarted,
            true, null, new Dictionary<string, string> { ["attempt"] = attempt.ToString() }), ct);

        var discovered = 0;
        var succeeded = 0;
        var skipped = 0;
        var failed = 0;
        var cursor = connection.ContinuationCursor;
        try
        {
            var errors = EmailIngestionSettings.Validate(connection.Settings, out var settings);
            if (settings is null) throw new EmailIngestionException("SettingsInvalid", errors[0]);
            var token = await ResolveTokenAsync(services, connection, ct);
            var page = await LoadMessagesAsync(settings, cursor, token, ct);
            var messages = page.Value.Where(value => settings.CaptureOriginalMessage ||
                settings.CaptureAttachments && value.HasAttachments).ToArray();
            foreach (var message in messages)
            {
                var items = new List<GraphAttachment>();
                if (settings.CaptureOriginalMessage && message.Size is > 0 &&
                    message.Size <= options.MaximumAttachmentBytes)
                    items.Add(new(OriginalMessageId, OriginalMessageName(message), "message/rfc822",
                        message.Size, false, "#contentverse.originalMessage", true));
                if (settings.CaptureAttachments && message.HasAttachments)
                    items.AddRange((await LoadAttachmentsAsync(settings, message.Id, token, ct))
                        .Where(value => Supported(value, settings)));
                foreach (var attachment in items)
                {
                    discovered++;
                    var fingerprint = Fingerprint(connection.ConnectionId, message, attachment);
                    var itemId = Guid.NewGuid();
                    var itemStarted = DateTimeOffset.UtcNow;
                    if (await executions.HasSucceededItemAsync(connection.TenantId, ProviderCode,
                            connection.ConnectionId, fingerprint, ct))
                    {
                        skipped++;
                        await executions.RecordItemAsync(Item(itemId, executionId, connection, message,
                            attachment, fingerprint, IntegrationExecutionItemStatus.Skipped, null, null, null,
                            itemStarted), ct);
                        continue;
                    }
                    await executions.RecordItemAsync(Item(itemId, executionId, connection, message,
                        attachment, fingerprint, IntegrationExecutionItemStatus.Processing, null, null, null,
                        itemStarted, false), ct);
                    try
                    {
                        var result = await IngestAttachmentAsync(services, connection, settings, message,
                            attachment, fingerprint, token, ct);
                        if (result.Skipped) skipped++; else succeeded++;
                        await executions.RecordItemAsync(Item(itemId, executionId, connection, message,
                            attachment, fingerprint, result.Skipped ? IntegrationExecutionItemStatus.Skipped
                                : IntegrationExecutionItemStatus.Succeeded, result.SessionId, null, null,
                            itemStarted), ct);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        failed++;
                        var safeDetail = IntegrationFailure.SafeDetail("Email item ingestion", exception);
                        await executions.RecordItemAsync(Item(itemId, executionId, connection, message,
                            attachment, fingerprint, IntegrationExecutionItemStatus.Failed, null,
                            ErrorCode(exception), safeDetail, itemStarted), ct);
                        logger.LogWarning("Email attachment {AttachmentId} failed in {ExecutionId} with {ErrorType}.",
                            attachment.Id, executionId, IntegrationFailure.ErrorType(exception));
                    }
                }
            }

            cursor = page.NextLink ?? page.DeltaLink ?? cursor;
            var hasMore = !string.IsNullOrWhiteSpace(page.NextLink);
            if (failed > 0)
            {
                await FailAsync(connections, executions, audit, connection, executionId, attempt,
                    discovered, succeeded, skipped, failed, cursor, "EmailAttachmentsFailed",
                    $"{failed} email item(s) failed.", settings.IntervalMinutes, ct);
                return;
            }
            var completedAt = DateTimeOffset.UtcNow;
            await executions.CompleteAsync(new(executionId, connection.TenantId,
                IntegrationExecutionStatus.Succeeded, discovered, succeeded, skipped, 0, cursor,
                null, null, null, completedAt), ct);
            await connections.CompleteRunAsync(connection.TenantId, connection.ConnectionId, _workerId, executionId,
                true, hasMore, cursor, null, hasMore ? completedAt : completedAt.AddMinutes(settings.IntervalMinutes), ct);
            await audit.AppendAsync(Event(connection, executionId, AuditAction.IntegrationExecutionCompleted,
                true, null, Counts(discovered, succeeded, skipped, 0)), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            var interval = EmailIngestionSettings.Validate(connection.Settings, out var parsed).Count == 0
                ? parsed!.IntervalMinutes : 15;
            await FailAsync(connections, executions, audit, connection, executionId, attempt,
                discovered, succeeded, skipped, Math.Max(failed, 1), cursor, ErrorCode(exception),
                IntegrationFailure.SafeDetail("Email ingestion", exception), interval, ct);
        }
    }

    private async ValueTask<MessagePage> LoadMessagesAsync(
        EmailIngestionSettings settings, string? cursor, string token, CancellationToken ct)
    {
        var uri = string.IsNullOrWhiteSpace(cursor)
            ? $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(settings.Mailbox)}/mailFolders/{Uri.EscapeDataString(settings.FolderId)}/messages/delta?$select=id,internetMessageId,subject,receivedDateTime,from,hasAttachments,size&$top={settings.MaximumMessagesPerRun}"
            : cursor;
        ValidateGraphUri(uri);
        using var request = GraphRequest(HttpMethod.Get, uri, token);
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new EmailIngestionException("GraphMessagesRejected", $"Microsoft Graph returned HTTP {(int)response.StatusCode}.");
        return await response.Content.ReadFromJsonAsync<MessagePage>(cancellationToken: ct)
            ?? throw new EmailIngestionException("GraphMessagesInvalid", "Microsoft Graph returned an empty message page.");
    }

    private async ValueTask<IReadOnlyList<GraphAttachment>> LoadAttachmentsAsync(
        EmailIngestionSettings settings, string messageId, string token, CancellationToken ct)
    {
        var uri = $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(settings.Mailbox)}/messages/{Uri.EscapeDataString(messageId)}/attachments?$select=id,name,contentType,size,isInline";
        using var request = GraphRequest(HttpMethod.Get, uri, token);
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new EmailIngestionException("GraphAttachmentsRejected", $"Microsoft Graph returned HTTP {(int)response.StatusCode}.");
        return (await response.Content.ReadFromJsonAsync<AttachmentPage>(cancellationToken: ct))?.Value
            ?? throw new EmailIngestionException("GraphAttachmentsInvalid", "Microsoft Graph returned invalid attachments.");
    }

    private async ValueTask<IngestResult> IngestAttachmentAsync(
        IServiceProvider services, IntegrationConnection connection, EmailIngestionSettings settings,
        GraphMessage message, GraphAttachment attachment, string fingerprint, string token, CancellationToken ct)
    {
        var capture = services.GetRequiredService<ICaptureRepository>();
        var documentTypes = services.GetRequiredService<IDocumentTypeRepository>();
        var workflows = services.GetRequiredService<IWorkflowRepository>();
        var objectStore = services.GetRequiredService<IEncryptedObjectStore>();
        var jobs = services.GetRequiredService<IDocumentJobQueue>();
        var profile = await capture.FindProfileAsync(connection.TenantId, settings.CaptureProfileId, ct)
            ?? throw new EmailIngestionException("CaptureProfileMissing", "Capture Profile no longer exists.");
        if (!profile.IsEnabled) throw new EmailIngestionException("CaptureProfileDisabled", "Capture Profile is disabled.");
        var documentType = await documentTypes.FindAsync(connection.TenantId, profile.DocumentTypeId, ct)
            ?? throw new EmailIngestionException("DocumentTypeMissing", "Capture Document Type no longer exists.");
        int? workflowVersion = null;
        if (profile.WorkflowId is Guid workflowId)
            workflowVersion = (await workflows.ListDocumentTypeAssignmentsAsync(connection.TenantId,
                profile.DocumentTypeId, ct)).Where(value => value.WorkflowId == workflowId)
                .Select(value => (int?)value.WorkflowVersionNumber).SingleOrDefault();

        var sessionId = Guid.NewGuid();
        var agentToken = CaptureSecurity.CreateAgentToken();
        var fileName = CleanName(attachment.Name, 512);
        var source = await capture.CreateSourceSessionAsync(new(sessionId, connection.TenantId,
            profile with { SourceKind = CaptureSourceKind.Email }, documentType.RowVersion, workflowVersion,
            connection.UpdatedBy, CaptureSecurity.HashAgentToken(agentToken), 1, DateTimeOffset.UtcNow.AddHours(1)),
            new(fingerprint, fileName, $"email/{connection.ConnectionId:N}/{SafeId(message.Id)}/{fileName}", null), ct);
        if (!source.UploadRequired) return new(source.Session.SessionId, true);

        var uri = attachment.IsOriginalMessage
            ? $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(settings.Mailbox)}/messages/{Uri.EscapeDataString(message.Id)}/$value"
            : $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(settings.Mailbox)}/messages/{Uri.EscapeDataString(message.Id)}/attachments/{Uri.EscapeDataString(attachment.Id)}/$value";
        using var request = GraphRequest(HttpMethod.Get, uri, token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(attachment.ContentType));
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new EmailIngestionException("GraphAttachmentFetchRejected", $"Microsoft Graph returned HTTP {(int)response.StatusCode}.");
        if (attachment.Size <= 0 || attachment.Size > options.MaximumAttachmentBytes)
            throw new EmailIngestionException("AttachmentSizeInvalid", "Email attachment exceeds the configured size limit.");
        var objectKey = CaptureObjectKey.Create(connection.TenantId, source.Session.SessionId, Guid.NewGuid());
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var stored = await objectStore.PutAsync(connection.TenantId, objectKey, stream, ct);
        if (stored.PlaintextSizeBytes <= 0 || stored.PlaintextSizeBytes > options.MaximumAttachmentBytes ||
            !attachment.IsOriginalMessage && stored.PlaintextSizeBytes != attachment.Size)
        {
            await objectStore.DeleteAsync(connection.TenantId, objectKey, CancellationToken.None);
            throw new EmailIngestionException("AttachmentIntegrityMismatch", "Email attachment size changed during intake.");
        }
        try
        {
            var committed = await capture.CommitPageAsync(new(Guid.NewGuid(), source.Session.SessionId,
                connection.TenantId, 1, fileName, attachment.ContentType, stored.StorageId, stored.ObjectKey,
                stored.EncryptionKeyId, stored.PlaintextSizeBytes, stored.CiphertextSizeBytes,
                stored.PlaintextSha256, DateTimeOffset.UtcNow), ct);
            if (committed.AlreadyExisted)
                await objectStore.DeleteAsync(connection.TenantId, objectKey, CancellationToken.None);
        }
        catch
        {
            await objectStore.DeleteAsync(connection.TenantId, objectKey, CancellationToken.None);
            throw;
        }
        var queued = await capture.QueueSessionAsync(connection.TenantId, source.Session.SessionId, 1, null, ct);
        await jobs.EnqueueAsync(new(Guid.NewGuid(), queued.TenantId, queued.InitiatedBy,
            DocumentJobType.BatchScanImport, queued.SessionId.ToString("N"), null,
            new Dictionary<string, string>
            {
                ["captureSessionId"] = queued.SessionId.ToString()
            }, DateTimeOffset.UtcNow, Priority: 25), ct);
        return new(queued.SessionId, source.AlreadyExisted);
    }

    private async ValueTask FailAsync(
        IIntegrationConnectionRepository connections, IIntegrationExecutionRepository executions,
        IAuditTrail audit, IntegrationConnection connection, Guid executionId, int attempt,
        int discovered, int succeeded, int skipped, int failed, string? cursor,
        string code, string message, int intervalMinutes, CancellationToken ct)
    {
        var completedAt = DateTimeOffset.UtcNow;
        var deadLettered = attempt >= IntegrationRetryPolicy.DefaultMaximumAttempts;
        var next = deadLettered ? completedAt.AddMinutes(intervalMinutes)
            : completedAt.Add(IntegrationRetryPolicy.DelayForAttempt(attempt));
        await executions.CompleteAsync(new(executionId, connection.TenantId,
            deadLettered ? IntegrationExecutionStatus.DeadLettered : IntegrationExecutionStatus.RetryScheduled,
            discovered, succeeded, skipped, failed, cursor, code, message,
            deadLettered ? null : next, completedAt), ct);
        await connections.CompleteRunAsync(connection.TenantId, connection.ConnectionId, _workerId, executionId,
            false, false, cursor, message, next, ct);
        await audit.AppendAsync(Event(connection, executionId, AuditAction.IntegrationExecutionFailed,
            false, message, new Dictionary<string, string>
            {
                ["errorCode"] = code, ["attempt"] = attempt.ToString(),
                ["deadLettered"] = deadLettered.ToString()
            }), ct);
    }

    private async ValueTask<string> ResolveTokenAsync(
        IServiceProvider services, IntegrationConnection connection, CancellationToken ct)
    {
        if (connection.AuthenticationMode != IntegrationAuthenticationMode.OAuth2 ||
            string.IsNullOrWhiteSpace(connection.SecretReference))
            throw new EmailIngestionException("CredentialUnavailable", "Microsoft Graph OAuth credential is unavailable.");
        var secret = await services.GetRequiredService<ISecretValueResolver>()
            .ResolveAsync(connection.TenantId, connection.SecretReference, ct);
        if (string.IsNullOrWhiteSpace(secret))
            throw new EmailIngestionException("CredentialUnavailable", "Microsoft Graph OAuth credential is unavailable.");
        MicrosoftGraphOAuthCredential credential;
        try { credential = MicrosoftGraphOAuthCredential.Parse(secret); }
        catch (ArgumentException) { throw new EmailIngestionException("CredentialInvalid", "Email ingestion credential is invalid."); }
        var tokenUri = $"https://login.microsoftonline.com/{Uri.EscapeDataString(credential.TenantId)}/oauth2/v2.0/token";
        using var request = new HttpRequestMessage(HttpMethod.Post, tokenUri)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = credential.ClientId,
                ["client_secret"] = credential.ClientSecret,
                ["scope"] = "https://graph.microsoft.com/.default",
                ["grant_type"] = "client_credentials"
            })
        };
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new EmailIngestionException("OAuthTokenRejected", $"Microsoft identity platform returned HTTP {(int)response.StatusCode}.");
        var token = await response.Content.ReadFromJsonAsync<OAuthTokenResponse>(cancellationToken: ct);
        return string.IsNullOrWhiteSpace(token?.AccessToken)
            ? throw new EmailIngestionException("OAuthTokenInvalid", "Microsoft identity platform returned an invalid access token.")
            : token.AccessToken;
    }

    private static HttpRequestMessage GraphRequest(HttpMethod method, string uri, string token)
    {
        ValidateGraphUri(uri);
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private static void ValidateGraphUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("graph.microsoft.com", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            throw new EmailIngestionException("GraphCursorInvalid", "Microsoft Graph continuation URL is invalid.");
    }

    private bool Supported(GraphAttachment value, EmailIngestionSettings settings) =>
        value.ODataType == "#microsoft.graph.fileAttachment" &&
        (settings.IncludeInlineAttachments || !value.IsInline) && value.Size > 0 &&
        value.Size <= options.MaximumAttachmentBytes &&
        value.ContentType is "application/pdf" or "image/jpeg" or "image/png" or "image/tiff";

    private static string Fingerprint(Guid connectionId, GraphMessage message, GraphAttachment attachment)
    {
        var value = string.Join('|', "email-ingestion:v2", connectionId.ToString("N"),
            message.InternetMessageId ?? message.Id,
            attachment.IsOriginalMessage ? "original" : attachment.Id, attachment.Size);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }

    private static RecordIntegrationExecutionItemCommand Item(
        Guid itemId, Guid executionId, IntegrationConnection connection, GraphMessage message,
        GraphAttachment attachment, string fingerprint, IntegrationExecutionItemStatus status,
        Guid? sessionId, string? errorCode, string? errorMessage, DateTimeOffset startedAt,
        bool completed = true) => new(itemId, executionId, connection.TenantId, ProviderCode,
        connection.ConnectionId, $"{message.Id}/{attachment.Id}", fingerprint, status, sessionId,
        errorCode, errorMessage, startedAt, completed ? DateTimeOffset.UtcNow : null);

    private static AuditEvent Event(
        IntegrationConnection connection, Guid executionId, string action, bool succeeded,
        string? error, IReadOnlyDictionary<string, string> metadata) => new(Guid.NewGuid(),
        connection.TenantId, connection.UpdatedBy, action, "IntegrationExecution", executionId.ToString(),
        succeeded, error, new Dictionary<string, string>(metadata)
        {
            ["provider"] = ProviderCode, ["connectionId"] = connection.ConnectionId.ToString()
        }, DateTimeOffset.UtcNow);

    private static Dictionary<string, string> Counts(int discovered, int succeeded, int skipped, int failed) => new()
    {
        ["discovered"] = discovered.ToString(), ["succeeded"] = succeeded.ToString(),
        ["skipped"] = skipped.ToString(), ["failed"] = failed.ToString()
    };
    private static string ErrorCode(Exception value) => value is EmailIngestionException known
        ? known.Code : value.GetType().Name;
    private static string CleanName(string value, int maximum)
    {
        var clean = Path.GetFileName(value.Trim()).Replace('\0', '-').Trim();
        if (clean.Length == 0) clean = "email-attachment";
        return clean[..Math.Min(clean.Length, maximum)];
    }
    private const string OriginalMessageId = "__original-message__";
    private static string OriginalMessageName(GraphMessage message)
    {
        var subject = string.IsNullOrWhiteSpace(message.Subject) ? "email-message" : message.Subject;
        var clean = string.Concat(subject.Select(character => Path.GetInvalidFileNameChars().Contains(character) ||
            char.IsControl(character) ? '-' : character)).Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(clean)) clean = "email-message";
        return $"{clean[..Math.Min(clean.Length, 240)]}.eml";
    }
    private static string SafeId(string value) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24];

    private sealed record IngestResult(Guid SessionId, bool Skipped);
    private sealed record MessagePage(
        [property: JsonPropertyName("value")] IReadOnlyList<GraphMessage> Value,
        [property: JsonPropertyName("@odata.nextLink")] string? NextLink,
        [property: JsonPropertyName("@odata.deltaLink")] string? DeltaLink);
    private sealed record AttachmentPage(
        [property: JsonPropertyName("value")] IReadOnlyList<GraphAttachment> Value);
    private sealed record OAuthTokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken);
    private sealed record GraphMessage(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("internetMessageId")] string? InternetMessageId,
        [property: JsonPropertyName("subject")] string? Subject,
        [property: JsonPropertyName("receivedDateTime")] DateTimeOffset? ReceivedDateTime,
        [property: JsonPropertyName("hasAttachments")] bool HasAttachments,
        [property: JsonPropertyName("size")] long Size);
    private sealed record GraphAttachment(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("contentType")] string ContentType,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("isInline")] bool IsInline,
        [property: JsonPropertyName("@odata.type")] string ODataType,
        bool IsOriginalMessage = false);
    private sealed class EmailIngestionException(string code, string message) : InvalidOperationException(message)
    {
        public string Code { get; } = code;
    }
}

public sealed record EmailIngestionWorkerOptions(
    int PollIntervalSeconds, int LeaseMinutes, long MaximumAttachmentBytes)
{
    public static EmailIngestionWorkerOptions From(IConfiguration configuration) => new(
        Math.Clamp(configuration.GetValue("EmailIngestionWorker:PollIntervalSeconds", 5), 1, 300),
        Math.Clamp(configuration.GetValue("EmailIngestionWorker:LeaseMinutes", 10), 1, 60),
        Math.Clamp(configuration.GetValue("EmailIngestionWorker:MaximumAttachmentBytes", 67108864L),
            1, 67108864L));
}

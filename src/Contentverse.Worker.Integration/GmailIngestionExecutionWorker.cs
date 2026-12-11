using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

public sealed class GmailIngestionExecutionWorker(
    IServiceScopeFactory scopeFactory,
    IHttpClientFactory httpClientFactory,
    EmailIngestionWorkerOptions options,
    ILogger<GmailIngestionExecutionWorker> logger) : BackgroundService
{
    public const string HttpClientName = "GmailEmailIngestion";
    private const string ProviderCode = GmailIngestionSettings.ProviderCode;
    private readonly string _workerId = $"{Environment.MachineName}:{Environment.ProcessId}:gmail-ingestion";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Gmail ingestion worker {WorkerId} started.", _workerId);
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
                logger.LogError("Gmail ingestion polling failed with {ErrorType}.",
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
        var executionId = Guid.NewGuid();
        var startedAt = DateTimeOffset.UtcNow;
        await executions.StartAsync(new(executionId, connection.TenantId, ProviderCode,
            "IntegrationConnection", connection.ConnectionId,
            connection.FailureCount > 0 ? IntegrationExecutionTrigger.Retry : IntegrationExecutionTrigger.Schedule,
            attempt, IntegrationRetryPolicy.DefaultMaximumAttempts, _workerId, startedAt), ct);
        await audit.AppendAsync(Event(connection, executionId, AuditAction.IntegrationExecutionStarted,
            true, null, new Dictionary<string, string> { ["attempt"] = attempt.ToString() }), ct);

        var discovered = 0;
        var succeeded = 0;
        var skipped = 0;
        var failed = 0;
        var cursor = connection.ContinuationCursor;
        try
        {
            var errors = GmailIngestionSettings.Validate(connection.Settings, out var settings);
            if (settings is null) throw new GmailIngestionException("SettingsInvalid", errors[0]);
            var token = await ResolveTokenAsync(services, connection, ct);
            var page = await LoadMessageIdsAsync(settings, cursor, token, ct);
            foreach (var messageId in page.MessageIds.Distinct(StringComparer.Ordinal))
            {
                var message = await LoadMessageAsync(settings, messageId, token, ct);
                var items = CaptureItems(message, settings);
                foreach (var item in items)
                {
                    discovered++;
                    var fingerprint = Fingerprint(connection.ConnectionId, message, item);
                    var itemId = Guid.NewGuid();
                    var itemStarted = DateTimeOffset.UtcNow;
                    if (await executions.HasSucceededItemAsync(connection.TenantId, ProviderCode,
                            connection.ConnectionId, fingerprint, ct))
                    {
                        skipped++;
                        await executions.RecordItemAsync(Item(itemId, executionId, connection, message, item,
                            fingerprint, IntegrationExecutionItemStatus.Skipped, null, null, null, itemStarted), ct);
                        continue;
                    }
                    await executions.RecordItemAsync(Item(itemId, executionId, connection, message, item,
                        fingerprint, IntegrationExecutionItemStatus.Processing, null, null, null, itemStarted, false), ct);
                    try
                    {
                        var content = await LoadItemContentAsync(settings, message, item, token, ct);
                        var result = await IngestAsync(services, connection, settings, message, item,
                            fingerprint, content, ct);
                        if (result.Skipped) skipped++; else succeeded++;
                        await executions.RecordItemAsync(Item(itemId, executionId, connection, message, item,
                            fingerprint, result.Skipped ? IntegrationExecutionItemStatus.Skipped
                                : IntegrationExecutionItemStatus.Succeeded, result.SessionId, null, null,
                            itemStarted), ct);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        failed++;
                        var safeDetail = IntegrationFailure.SafeDetail("Gmail item ingestion", exception);
                        await executions.RecordItemAsync(Item(itemId, executionId, connection, message, item,
                            fingerprint, IntegrationExecutionItemStatus.Failed, null, ErrorCode(exception),
                            safeDetail, itemStarted), ct);
                        logger.LogWarning("Gmail item failed in {ExecutionId} with {ErrorType}.",
                            executionId, IntegrationFailure.ErrorType(exception));
                    }
                }
            }

            cursor = page.NextCursor;
            if (failed > 0)
            {
                await FailAsync(connections, executions, audit, connection, executionId, attempt,
                    discovered, succeeded, skipped, failed, cursor, "GmailItemsFailed",
                    $"{failed} Gmail item(s) failed.", settings.IntervalMinutes, ct);
                return;
            }
            var completedAt = DateTimeOffset.UtcNow;
            await executions.CompleteAsync(new(executionId, connection.TenantId,
                IntegrationExecutionStatus.Succeeded, discovered, succeeded, skipped, 0, cursor,
                null, null, null, completedAt), ct);
            await connections.CompleteRunAsync(connection.TenantId, connection.ConnectionId, _workerId, executionId,
                true, page.HasMore, cursor, null,
                page.HasMore ? completedAt : completedAt.AddMinutes(settings.IntervalMinutes), ct);
            await audit.AppendAsync(Event(connection, executionId, AuditAction.IntegrationExecutionCompleted,
                true, null, Counts(discovered, succeeded, skipped, 0)), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            var interval = GmailIngestionSettings.Validate(connection.Settings, out var parsed).Count == 0
                ? parsed!.IntervalMinutes : 15;
            await FailAsync(connections, executions, audit, connection, executionId, attempt,
                discovered, succeeded, skipped, Math.Max(failed, 1), cursor, ErrorCode(exception),
                IntegrationFailure.SafeDetail("Gmail ingestion", exception), interval, ct);
        }
    }

    private async ValueTask<GmailMessageIdPage> LoadMessageIdsAsync(
        GmailIngestionSettings settings, string? cursorValue, string token, CancellationToken ct)
    {
        var cursor = GmailCursor.Decode(cursorValue);
        if (cursor is null || cursor.Phase == GmailCursor.Initial)
        {
            var baseline = cursor?.HistoryId ?? await LoadCurrentHistoryIdAsync(settings, token, ct);
            var uri = $"https://gmail.googleapis.com/gmail/v1/users/{Uri.EscapeDataString(settings.Mailbox)}/messages" +
                      $"?labelIds={Uri.EscapeDataString(settings.LabelId)}&maxResults={settings.MaximumMessagesPerRun}";
            if (!string.IsNullOrWhiteSpace(cursor?.PageToken))
                uri += $"&pageToken={Uri.EscapeDataString(cursor.PageToken)}";
            var response = await GetJsonAsync<GmailListResponse>(uri, token, "GmailMessagesInvalid", ct);
            var ids = response.Messages?.Select(value => value.Id).Where(value => !string.IsNullOrWhiteSpace(value)).ToArray() ?? [];
            var next = !string.IsNullOrWhiteSpace(response.NextPageToken)
                ? new GmailCursor(GmailCursor.Initial, baseline, response.NextPageToken).Encode()
                : new GmailCursor(GmailCursor.History, baseline, null).Encode();
            return new(ids!, next, !string.IsNullOrWhiteSpace(response.NextPageToken));
        }

        var historyUri = $"https://gmail.googleapis.com/gmail/v1/users/{Uri.EscapeDataString(settings.Mailbox)}/history" +
                         $"?startHistoryId={Uri.EscapeDataString(cursor.HistoryId)}&historyTypes=messageAdded" +
                         $"&labelId={Uri.EscapeDataString(settings.LabelId)}&maxResults={settings.MaximumMessagesPerRun}";
        if (!string.IsNullOrWhiteSpace(cursor.PageToken))
            historyUri += $"&pageToken={Uri.EscapeDataString(cursor.PageToken)}";
        GmailHistoryResponse history;
        try
        {
            history = await GetJsonAsync<GmailHistoryResponse>(historyUri, token, "GmailHistoryInvalid", ct);
        }
        catch (GmailIngestionException exception) when (exception.Code == "GmailHistoryExpired")
        {
            return await LoadMessageIdsAsync(settings, null, token, ct);
        }
        var idsFromHistory = history.History?.SelectMany(value => value.MessagesAdded ?? [])
            .Select(value => value.Message.Id).Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal).ToArray() ?? [];
        var hasMoreHistory = !string.IsNullOrWhiteSpace(history.NextPageToken);
        var historyId = hasMoreHistory || string.IsNullOrWhiteSpace(history.HistoryId)
            ? cursor.HistoryId : history.HistoryId;
        var nextCursor = new GmailCursor(GmailCursor.History, historyId, history.NextPageToken).Encode();
        return new(idsFromHistory!, nextCursor, hasMoreHistory);
    }

    private async ValueTask<string> LoadCurrentHistoryIdAsync(
        GmailIngestionSettings settings, string token, CancellationToken ct)
    {
        var uri = $"https://gmail.googleapis.com/gmail/v1/users/{Uri.EscapeDataString(settings.Mailbox)}/profile";
        var profile = await GetJsonAsync<GmailProfile>(uri, token, "GmailProfileInvalid", ct);
        return string.IsNullOrWhiteSpace(profile.HistoryId)
            ? throw new GmailIngestionException("GmailProfileInvalid", "Gmail profile did not return a history cursor.")
            : profile.HistoryId;
    }

    private async ValueTask<GmailMessage> LoadMessageAsync(
        GmailIngestionSettings settings, string messageId, string token, CancellationToken ct)
    {
        var uri = $"https://gmail.googleapis.com/gmail/v1/users/{Uri.EscapeDataString(settings.Mailbox)}/messages/" +
                  $"{Uri.EscapeDataString(messageId)}?format=full";
        return await GetJsonAsync<GmailMessage>(uri, token, "GmailMessageInvalid", ct);
    }

    private IReadOnlyList<GmailCaptureItem> CaptureItems(GmailMessage message, GmailIngestionSettings settings)
    {
        var result = new List<GmailCaptureItem>();
        if (settings.CaptureOriginalMessage && message.SizeEstimate is > 0 &&
            message.SizeEstimate <= options.MaximumAttachmentBytes)
            result.Add(new("original", OriginalMessageName(message), "message/rfc822",
                message.SizeEstimate, null, null, true, false));
        if (settings.CaptureAttachments && message.Payload is not null)
            AddParts(message.Payload, settings, result);
        return result;
    }

    private void AddParts(GmailPart part, GmailIngestionSettings settings, List<GmailCaptureItem> result)
    {
        if (!string.IsNullOrWhiteSpace(part.FileName) && part.Body is { Size: > 0 } &&
            part.Body.Size <= options.MaximumAttachmentBytes && SupportedMediaType(part.MimeType))
        {
            var inline = Header(part.Headers, "Content-Disposition")?.StartsWith("inline", StringComparison.OrdinalIgnoreCase) == true;
            if (settings.IncludeInlineAttachments || !inline)
                result.Add(new($"part:{part.PartId}", CleanName(part.FileName, 512), part.MimeType,
                    part.Body.Size, part.Body.AttachmentId, part.Body.Data, false, inline));
        }
        foreach (var child in part.Parts ?? []) AddParts(child, settings, result);
    }

    private async ValueTask<byte[]> LoadItemContentAsync(
        GmailIngestionSettings settings, GmailMessage message, GmailCaptureItem item,
        string token, CancellationToken ct)
    {
        if (item.Original)
        {
            var uri = $"https://gmail.googleapis.com/gmail/v1/users/{Uri.EscapeDataString(settings.Mailbox)}/messages/" +
                      $"{Uri.EscapeDataString(message.Id)}?format=raw";
            var raw = await GetJsonAsync<GmailRawMessage>(uri, token, "GmailRawMessageInvalid", ct);
            return DecodeBase64Url(raw.Raw);
        }
        if (!string.IsNullOrWhiteSpace(item.InlineData)) return DecodeBase64Url(item.InlineData);
        if (string.IsNullOrWhiteSpace(item.AttachmentId))
            throw new GmailIngestionException("GmailAttachmentInvalid", "Gmail attachment has no content identifier.");
        var attachmentUri = $"https://gmail.googleapis.com/gmail/v1/users/{Uri.EscapeDataString(settings.Mailbox)}/messages/" +
                            $"{Uri.EscapeDataString(message.Id)}/attachments/{Uri.EscapeDataString(item.AttachmentId)}";
        var attachment = await GetJsonAsync<GmailAttachmentBody>(attachmentUri, token, "GmailAttachmentInvalid", ct);
        return DecodeBase64Url(attachment.Data);
    }

    private async ValueTask<T> GetJsonAsync<T>(
        string uri, string token, string invalidCode, CancellationToken ct)
    {
        ValidateGmailUri(uri);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound && uri.Contains("/history?", StringComparison.Ordinal))
            throw new GmailIngestionException("GmailHistoryExpired", "Gmail history cursor expired.");
        if (!response.IsSuccessStatusCode)
            throw new GmailIngestionException("GmailRequestRejected", $"Gmail returned HTTP {(int)response.StatusCode}.");
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct)
            ?? throw new GmailIngestionException(invalidCode, "Gmail returned an empty or invalid response.");
    }

    private async ValueTask<IngestResult> IngestAsync(
        IServiceProvider services, IntegrationConnection connection, GmailIngestionSettings settings,
        GmailMessage message, GmailCaptureItem item, string fingerprint, byte[] content, CancellationToken ct)
    {
        if (content.Length <= 0 || content.LongLength > options.MaximumAttachmentBytes)
            throw new GmailIngestionException("GmailContentSizeInvalid", "Gmail content exceeds the configured size limit.");
        var capture = services.GetRequiredService<ICaptureRepository>();
        var documentTypes = services.GetRequiredService<IDocumentTypeRepository>();
        var workflows = services.GetRequiredService<IWorkflowRepository>();
        var objectStore = services.GetRequiredService<IEncryptedObjectStore>();
        var jobs = services.GetRequiredService<IDocumentJobQueue>();
        var profile = await capture.FindProfileAsync(connection.TenantId, settings.CaptureProfileId, ct)
            ?? throw new GmailIngestionException("CaptureProfileMissing", "Capture Profile no longer exists.");
        if (!profile.IsEnabled) throw new GmailIngestionException("CaptureProfileDisabled", "Capture Profile is disabled.");
        var documentType = await documentTypes.FindAsync(connection.TenantId, profile.DocumentTypeId, ct)
            ?? throw new GmailIngestionException("DocumentTypeMissing", "Capture Document Type no longer exists.");
        int? workflowVersion = null;
        if (profile.WorkflowId is Guid workflowId)
            workflowVersion = (await workflows.ListDocumentTypeAssignmentsAsync(connection.TenantId,
                profile.DocumentTypeId, ct)).Where(value => value.WorkflowId == workflowId)
                .Select(value => (int?)value.WorkflowVersionNumber).SingleOrDefault();

        var sessionId = Guid.NewGuid();
        var agentToken = CaptureSecurity.CreateAgentToken();
        var source = await capture.CreateSourceSessionAsync(new(sessionId, connection.TenantId,
            profile with { SourceKind = CaptureSourceKind.Email }, documentType.RowVersion, workflowVersion,
            connection.UpdatedBy, CaptureSecurity.HashAgentToken(agentToken), 1, DateTimeOffset.UtcNow.AddHours(1)),
            new(fingerprint, item.FileName,
                $"gmail/{connection.ConnectionId:N}/{SafeId(message.Id)}/{item.FileName}", null), ct);
        if (!source.UploadRequired) return new(source.Session.SessionId, true);

        var objectKey = CaptureObjectKey.Create(connection.TenantId, source.Session.SessionId, Guid.NewGuid());
        await using var input = new MemoryStream(content, writable: false);
        var stored = await objectStore.PutAsync(connection.TenantId, objectKey, input, ct);
        try
        {
            var committed = await capture.CommitPageAsync(new(Guid.NewGuid(), source.Session.SessionId,
                connection.TenantId, 1, item.FileName, item.MediaType, stored.StorageId, stored.ObjectKey,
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

    private async ValueTask<string> ResolveTokenAsync(
        IServiceProvider services, IntegrationConnection connection, CancellationToken ct)
    {
        if (connection.AuthenticationMode != IntegrationAuthenticationMode.OAuth2 ||
            string.IsNullOrWhiteSpace(connection.SecretReference))
            throw new GmailIngestionException("CredentialUnavailable", "Gmail OAuth credential is unavailable.");
        var secret = await services.GetRequiredService<ISecretValueResolver>()
            .ResolveAsync(connection.TenantId, connection.SecretReference, ct);
        if (string.IsNullOrWhiteSpace(secret))
            throw new GmailIngestionException("CredentialUnavailable", "Gmail OAuth credential is unavailable.");
        GmailOAuthCredential credential;
        try { credential = GmailOAuthCredential.Parse(secret); }
        catch (ArgumentException) { throw new GmailIngestionException("CredentialInvalid", "Gmail ingestion credential is invalid."); }
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = credential.ClientId,
                ["client_secret"] = credential.ClientSecret,
                ["refresh_token"] = credential.RefreshToken,
                ["grant_type"] = "refresh_token"
            })
        };
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new GmailIngestionException("OAuthTokenRejected", $"Google OAuth returned HTTP {(int)response.StatusCode}.");
        var token = await response.Content.ReadFromJsonAsync<OAuthTokenResponse>(cancellationToken: ct);
        return string.IsNullOrWhiteSpace(token?.AccessToken)
            ? throw new GmailIngestionException("OAuthTokenInvalid", "Google OAuth returned an invalid access token.")
            : token.AccessToken;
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

    private static void ValidateGmailUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("gmail.googleapis.com", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            throw new GmailIngestionException("GmailCursorInvalid", "Gmail request URL is invalid.");
    }

    private static byte[] DecodeBase64Url(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new GmailIngestionException("GmailContentInvalid", "Gmail returned empty message content.");
        var normalized = value.Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight(normalized.Length + (4 - normalized.Length % 4) % 4, '=');
        try { return Convert.FromBase64String(normalized); }
        catch (FormatException) { throw new GmailIngestionException("GmailContentInvalid", "Gmail returned invalid message content."); }
    }

    private static bool SupportedMediaType(string value) =>
        value is "application/pdf" or "image/jpeg" or "image/png" or "image/tiff";
    private static string? Header(IReadOnlyList<GmailHeader>? headers, string name) =>
        headers?.FirstOrDefault(value => value.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
    private static string? MessageHeader(GmailMessage message, string name) => Header(message.Payload?.Headers, name);
    private static string OriginalMessageName(GmailMessage message)
    {
        var subject = MessageHeader(message, "Subject");
        var clean = CleanName(string.IsNullOrWhiteSpace(subject) ? "email-message" : subject, 240).TrimEnd('.');
        return $"{clean}.eml";
    }
    private static string CleanName(string value, int maximum)
    {
        var clean = string.Concat(Path.GetFileName(value.Trim()).Select(character =>
            Path.GetInvalidFileNameChars().Contains(character) || char.IsControl(character) ? '-' : character)).Trim();
        if (clean.Length == 0) clean = "email-item";
        return clean[..Math.Min(clean.Length, maximum)];
    }
    private static string Limit(string? value, int maximum) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value[..Math.Min(value.Length, maximum)];
    private static string SafeId(string value) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24];
    private static string Fingerprint(Guid connectionId, GmailMessage message, GmailCaptureItem item)
    {
        var value = string.Join('|', "gmail-ingestion:v1", connectionId.ToString("N"),
            MessageHeader(message, "Message-ID") ?? message.Id, item.Key, item.Size);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
    private static RecordIntegrationExecutionItemCommand Item(
        Guid itemId, Guid executionId, IntegrationConnection connection, GmailMessage message,
        GmailCaptureItem item, string fingerprint, IntegrationExecutionItemStatus status,
        Guid? sessionId, string? errorCode, string? errorMessage, DateTimeOffset startedAt,
        bool completed = true) => new(itemId, executionId, connection.TenantId, ProviderCode,
        connection.ConnectionId, $"{message.Id}/{item.Key}", fingerprint, status, sessionId,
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
    private static string ErrorCode(Exception value) => value is GmailIngestionException known
        ? known.Code : value.GetType().Name;

    private sealed record IngestResult(Guid SessionId, bool Skipped);
    private sealed record GmailMessageIdPage(IReadOnlyList<string> MessageIds, string NextCursor, bool HasMore);
    private sealed record GmailCaptureItem(string Key, string FileName, string MediaType, long Size,
        string? AttachmentId, string? InlineData, bool Original, bool Inline);
    private sealed record GmailListResponse(
        [property: JsonPropertyName("messages")] IReadOnlyList<GmailMessageReference>? Messages,
        [property: JsonPropertyName("nextPageToken")] string? NextPageToken);
    private sealed record GmailMessageReference([property: JsonPropertyName("id")] string Id);
    private sealed record GmailHistoryResponse(
        [property: JsonPropertyName("history")] IReadOnlyList<GmailHistoryRecord>? History,
        [property: JsonPropertyName("nextPageToken")] string? NextPageToken,
        [property: JsonPropertyName("historyId")] string? HistoryId);
    private sealed record GmailHistoryRecord(
        [property: JsonPropertyName("messagesAdded")] IReadOnlyList<GmailMessageAdded>? MessagesAdded);
    private sealed record GmailMessageAdded([property: JsonPropertyName("message")] GmailMessageReference Message);
    private sealed record GmailProfile([property: JsonPropertyName("historyId")] string HistoryId);
    private sealed record GmailRawMessage([property: JsonPropertyName("raw")] string Raw);
    private sealed record GmailAttachmentBody([property: JsonPropertyName("data")] string Data);
    private sealed record GmailMessage(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("sizeEstimate")] long SizeEstimate,
        [property: JsonPropertyName("payload")] GmailPart? Payload);
    private sealed record GmailPart(
        [property: JsonPropertyName("partId")] string PartId,
        [property: JsonPropertyName("mimeType")] string MimeType,
        [property: JsonPropertyName("filename")] string FileName,
        [property: JsonPropertyName("headers")] IReadOnlyList<GmailHeader>? Headers,
        [property: JsonPropertyName("body")] GmailPartBody? Body,
        [property: JsonPropertyName("parts")] IReadOnlyList<GmailPart>? Parts);
    private sealed record GmailHeader(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("value")] string Value);
    private sealed record GmailPartBody(
        [property: JsonPropertyName("attachmentId")] string? AttachmentId,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("data")] string? Data);
    private sealed record OAuthTokenResponse([property: JsonPropertyName("access_token")] string AccessToken);

    private sealed record GmailCursor(string Phase, string HistoryId, string? PageToken)
    {
        public const string Initial = "initial";
        public const string History = "history";
        public string Encode() => "gmail:" + Convert.ToBase64String(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        public static GmailCursor? Decode(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            if (!value.StartsWith("gmail:", StringComparison.Ordinal))
                throw new GmailIngestionException("GmailCursorInvalid", "Gmail synchronization cursor is invalid.");
            try
            {
                var encoded = value[6..].Replace('-', '+').Replace('_', '/');
                encoded = encoded.PadRight(encoded.Length + (4 - encoded.Length % 4) % 4, '=');
                return JsonSerializer.Deserialize<GmailCursor>(Convert.FromBase64String(encoded))
                    ?? throw new JsonException();
            }
            catch (Exception exception) when (exception is FormatException or JsonException)
            {
                throw new GmailIngestionException("GmailCursorInvalid", "Gmail synchronization cursor is invalid.");
            }
        }
    }

    private sealed class GmailIngestionException(string code, string message) : InvalidOperationException(message)
    {
        public string Code { get; } = code;
    }
}

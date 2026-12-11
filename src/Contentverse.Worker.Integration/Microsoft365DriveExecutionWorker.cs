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

public sealed class Microsoft365DriveExecutionWorker(
    IServiceScopeFactory scopeFactory,
    IHttpClientFactory httpClientFactory,
    Microsoft365DriveWorkerOptions options,
    ILogger<Microsoft365DriveExecutionWorker> logger) : BackgroundService
{
    public const string HttpClientName = "Microsoft365DriveIntegration";
    private const string ProviderCode = Microsoft365DriveSettings.ProviderCode;
    private readonly string _workerId = $"{Environment.MachineName}:{Environment.ProcessId}:microsoft-365-drive";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Microsoft 365 drive integration worker {WorkerId} started.", _workerId);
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
                logger.LogError("Microsoft 365 drive polling failed with {ErrorType}.",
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
            var errors = Microsoft365DriveSettings.Validate(connection.Settings, out var settings);
            if (settings is null) throw new DriveIntegrationException("SettingsInvalid", errors[0]);
            var token = await ResolveTokenAsync(services, connection, ct);
            var page = await LoadDeltaAsync(settings, cursor, token, ct);
            foreach (var item in page.Value.Where(Supported))
            {
                discovered++;
                var fingerprint = Fingerprint(connection.ConnectionId, settings.DriveId, item);
                var itemId = Guid.NewGuid();
                var itemStarted = DateTimeOffset.UtcNow;
                if (await executions.HasSucceededItemAsync(connection.TenantId, ProviderCode,
                        connection.ConnectionId, fingerprint, ct))
                {
                    skipped++;
                    await executions.RecordItemAsync(Item(itemId, executionId, connection, item,
                        fingerprint, IntegrationExecutionItemStatus.Skipped, null, null, null, itemStarted), ct);
                    continue;
                }
                await executions.RecordItemAsync(Item(itemId, executionId, connection, item,
                    fingerprint, IntegrationExecutionItemStatus.Processing, null, null, null, itemStarted, false), ct);
                try
                {
                    var result = await IngestAsync(services, connection, settings, item, fingerprint, ct);
                    if (result.Skipped) skipped++; else succeeded++;
                    await executions.RecordItemAsync(Item(itemId, executionId, connection, item, fingerprint,
                        result.Skipped ? IntegrationExecutionItemStatus.Skipped : IntegrationExecutionItemStatus.Succeeded,
                        result.SessionId, null, null, itemStarted), ct);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failed++;
                    var safeDetail = IntegrationFailure.SafeDetail("Microsoft 365 item ingestion", exception);
                    await executions.RecordItemAsync(Item(itemId, executionId, connection, item, fingerprint,
                        IntegrationExecutionItemStatus.Failed, null, ErrorCode(exception), safeDetail,
                        itemStarted), ct);
                    logger.LogWarning("Microsoft 365 item failed in {ExecutionId} with {ErrorType}.",
                        executionId, IntegrationFailure.ErrorType(exception));
                }
            }

            cursor = page.NextLink ?? page.DeltaLink ?? cursor;
            var hasMore = !string.IsNullOrWhiteSpace(page.NextLink);
            if (failed > 0)
            {
                await FailAsync(connections, executions, audit, connection, executionId, attempt,
                    discovered, succeeded, skipped, failed, cursor, "DriveItemsFailed",
                    $"{failed} Microsoft 365 file(s) failed.", settings.IntervalMinutes, ct);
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
            var interval = Microsoft365DriveSettings.Validate(connection.Settings, out var parsed).Count == 0
                ? parsed!.IntervalMinutes : 15;
            await FailAsync(connections, executions, audit, connection, executionId, attempt,
                discovered, succeeded, skipped, Math.Max(failed, 1), cursor, ErrorCode(exception),
                IntegrationFailure.SafeDetail("Microsoft 365 drive ingestion", exception), interval, ct);
        }
    }

    private async ValueTask<DrivePage> LoadDeltaAsync(
        Microsoft365DriveSettings settings, string? cursor, string token, CancellationToken ct)
    {
        var uri = string.IsNullOrWhiteSpace(cursor)
            ? $"https://graph.microsoft.com/v1.0/drives/{Uri.EscapeDataString(settings.DriveId)}/items/{Uri.EscapeDataString(settings.FolderItemId)}/delta?$select=id,name,size,eTag,file,folder,deleted,parentReference,@microsoft.graph.downloadUrl&$top={settings.MaximumItemsPerRun}"
            : cursor;
        ValidateGraphUri(uri);
        using var request = GraphRequest(HttpMethod.Get, uri, token);
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new DriveIntegrationException("GraphDriveRejected", $"Microsoft Graph returned HTTP {(int)response.StatusCode}.");
        return await response.Content.ReadFromJsonAsync<DrivePage>(cancellationToken: ct)
            ?? throw new DriveIntegrationException("GraphDriveInvalid", "Microsoft Graph returned an empty drive page.");
    }

    private async ValueTask<IngestResult> IngestAsync(
        IServiceProvider services, IntegrationConnection connection, Microsoft365DriveSettings settings,
        DriveItem item, string fingerprint, CancellationToken ct)
    {
        ValidateDownloadUri(item.DownloadUrl!);
        var capture = services.GetRequiredService<ICaptureRepository>();
        var documentTypes = services.GetRequiredService<IDocumentTypeRepository>();
        var workflows = services.GetRequiredService<IWorkflowRepository>();
        var objectStore = services.GetRequiredService<IEncryptedObjectStore>();
        var jobs = services.GetRequiredService<IDocumentJobQueue>();
        var profile = await capture.FindProfileAsync(connection.TenantId, settings.CaptureProfileId, ct)
            ?? throw new DriveIntegrationException("CaptureProfileMissing", "Capture Profile no longer exists.");
        if (!profile.IsEnabled) throw new DriveIntegrationException("CaptureProfileDisabled", "Capture Profile is disabled.");
        var documentType = await documentTypes.FindAsync(connection.TenantId, profile.DocumentTypeId, ct)
            ?? throw new DriveIntegrationException("DocumentTypeMissing", "Capture Document Type no longer exists.");
        int? workflowVersion = null;
        if (profile.WorkflowId is Guid workflowId)
            workflowVersion = (await workflows.ListDocumentTypeAssignmentsAsync(connection.TenantId,
                profile.DocumentTypeId, ct)).Where(value => value.WorkflowId == workflowId)
                .Select(value => (int?)value.WorkflowVersionNumber).SingleOrDefault();

        var sessionId = Guid.NewGuid();
        var agentToken = CaptureSecurity.CreateAgentToken();
        var fileName = CleanName(item.Name, 512);
        var source = await capture.CreateSourceSessionAsync(new(sessionId, connection.TenantId,
            profile with { SourceKind = CaptureSourceKind.Api }, documentType.RowVersion, workflowVersion,
            connection.UpdatedBy, CaptureSecurity.HashAgentToken(agentToken), 1, DateTimeOffset.UtcNow.AddHours(1)),
            new(fingerprint, fileName, $"microsoft-365/{connection.ConnectionId:N}/{SafeId(item.Id)}/{fileName}", null), ct);
        if (!source.UploadRequired) return new(source.Session.SessionId, true);

        using var request = new HttpRequestMessage(HttpMethod.Get, item.DownloadUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(item.File!.MimeType));
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new DriveIntegrationException("DriveFileFetchRejected", $"Microsoft 365 file returned HTTP {(int)response.StatusCode}.");
        var objectKey = CaptureObjectKey.Create(connection.TenantId, source.Session.SessionId, Guid.NewGuid());
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var stored = await objectStore.PutAsync(connection.TenantId, objectKey, stream, ct);
        if (stored.PlaintextSizeBytes != item.Size)
        {
            await objectStore.DeleteAsync(connection.TenantId, objectKey, CancellationToken.None);
            throw new DriveIntegrationException("DriveFileIntegrityMismatch", "Microsoft 365 file size changed during intake.");
        }
        try
        {
            var committed = await capture.CommitPageAsync(new(Guid.NewGuid(), source.Session.SessionId,
                connection.TenantId, 1, fileName, item.File.MimeType, stored.StorageId, stored.ObjectKey,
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
            throw new DriveIntegrationException("CredentialUnavailable", "Microsoft Graph OAuth credential is unavailable.");
        var secret = await services.GetRequiredService<ISecretValueResolver>()
            .ResolveAsync(connection.TenantId, connection.SecretReference, ct);
        if (string.IsNullOrWhiteSpace(secret))
            throw new DriveIntegrationException("CredentialUnavailable", "Microsoft Graph OAuth credential is unavailable.");
        MicrosoftGraphOAuthCredential credential;
        try { credential = MicrosoftGraphOAuthCredential.Parse(secret); }
        catch (ArgumentException) { throw new DriveIntegrationException("CredentialInvalid", "Microsoft 365 drive credential is invalid."); }
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://login.microsoftonline.com/{Uri.EscapeDataString(credential.TenantId)}/oauth2/v2.0/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = credential.ClientId, ["client_secret"] = credential.ClientSecret,
                ["scope"] = "https://graph.microsoft.com/.default", ["grant_type"] = "client_credentials"
            })
        };
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new DriveIntegrationException("OAuthTokenRejected", $"Microsoft identity platform returned HTTP {(int)response.StatusCode}.");
        var token = await response.Content.ReadFromJsonAsync<OAuthTokenResponse>(cancellationToken: ct);
        return string.IsNullOrWhiteSpace(token?.AccessToken)
            ? throw new DriveIntegrationException("OAuthTokenInvalid", "Microsoft identity platform returned an invalid access token.")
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
            { ["errorCode"] = code, ["attempt"] = attempt.ToString(), ["deadLettered"] = deadLettered.ToString() }), ct);
    }

    private bool Supported(DriveItem item) => item.Deleted is null && item.Folder is null && item.File is not null &&
        item.Size > 0 && item.Size <= options.MaximumFileBytes && !string.IsNullOrWhiteSpace(item.DownloadUrl) &&
        item.File.MimeType is "application/pdf" or "image/jpeg" or "image/png" or "image/tiff";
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
            throw new DriveIntegrationException("GraphCursorInvalid", "Microsoft Graph continuation URL is invalid.");
    }
    private static void ValidateDownloadUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.EndsWith(".sharepoint.com", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            throw new DriveIntegrationException("DriveDownloadUrlInvalid", "Microsoft 365 download URL is invalid.");
    }
    private static string Fingerprint(Guid connectionId, string driveId, DriveItem item)
    {
        var identity = string.Join('|', "microsoft-365-drive:v1", connectionId.ToString("N"),
            driveId, item.Id, item.ETag ?? string.Empty, item.Size);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }
    private static RecordIntegrationExecutionItemCommand Item(
        Guid itemId, Guid executionId, IntegrationConnection connection, DriveItem item, string fingerprint,
        IntegrationExecutionItemStatus status, Guid? sessionId, string? errorCode, string? errorMessage,
        DateTimeOffset startedAt, bool completed = true) => new(itemId, executionId, connection.TenantId,
        ProviderCode, connection.ConnectionId, item.Id, fingerprint, status, sessionId, errorCode,
        errorMessage, startedAt, completed ? DateTimeOffset.UtcNow : null);
    private static AuditEvent Event(
        IntegrationConnection connection, Guid executionId, string action, bool succeeded, string? error,
        IReadOnlyDictionary<string, string> metadata) => new(Guid.NewGuid(), connection.TenantId,
        connection.UpdatedBy, action, "IntegrationExecution", executionId.ToString(), succeeded, error,
        new Dictionary<string, string>(metadata)
        { ["provider"] = ProviderCode, ["connectionId"] = connection.ConnectionId.ToString() }, DateTimeOffset.UtcNow);
    private static Dictionary<string, string> Counts(int discovered, int succeeded, int skipped, int failed) => new()
    { ["discovered"] = discovered.ToString(), ["succeeded"] = succeeded.ToString(),
      ["skipped"] = skipped.ToString(), ["failed"] = failed.ToString() };
    private static string ErrorCode(Exception value) => value is DriveIntegrationException known
        ? known.Code : value.GetType().Name;
    private static string CleanName(string value, int maximum)
    {
        var clean = Path.GetFileName(value.Trim()).Replace('\0', '-').Trim();
        if (clean.Length == 0) clean = "microsoft-365-file";
        return clean[..Math.Min(clean.Length, maximum)];
    }
    private static string SafeId(string value) => Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24];

    private sealed record DrivePage(
        [property: JsonPropertyName("value")] IReadOnlyList<DriveItem> Value,
        [property: JsonPropertyName("@odata.nextLink")] string? NextLink,
        [property: JsonPropertyName("@odata.deltaLink")] string? DeltaLink);
    private sealed record DriveItem(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("eTag")] string? ETag,
        [property: JsonPropertyName("file")] DriveFile? File,
        [property: JsonPropertyName("folder")] object? Folder,
        [property: JsonPropertyName("deleted")] object? Deleted,
        [property: JsonPropertyName("@microsoft.graph.downloadUrl")] string? DownloadUrl);
    private sealed record DriveFile([property: JsonPropertyName("mimeType")] string MimeType);
    private sealed record OAuthTokenResponse([property: JsonPropertyName("access_token")] string AccessToken);
    private sealed record IngestResult(Guid SessionId, bool Skipped);
    private sealed class DriveIntegrationException(string code, string message) : InvalidOperationException(message)
    { public string Code { get; } = code; }
}

public sealed record Microsoft365DriveWorkerOptions(
    int PollIntervalSeconds, int LeaseMinutes, long MaximumFileBytes)
{
    public static Microsoft365DriveWorkerOptions From(IConfiguration configuration) => new(
        Math.Clamp(configuration.GetValue("Microsoft365DriveWorker:PollIntervalSeconds", 5), 1, 300),
        Math.Clamp(configuration.GetValue("Microsoft365DriveWorker:LeaseMinutes", 10), 1, 60),
        Math.Clamp(configuration.GetValue("Microsoft365DriveWorker:MaximumFileBytes", 67108864L), 1, 67108864L));
}

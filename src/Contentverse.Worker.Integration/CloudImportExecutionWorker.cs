using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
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

public sealed record CloudImportWorkerOptions(
    string WorkerId,
    TimeSpan PollInterval,
    TimeSpan LeaseDuration,
    int MaximumItemsPerRun,
    long MaximumObjectBytes,
    IReadOnlyList<string> AllowedHosts)
{
    public static CloudImportWorkerOptions From(IConfiguration configuration) => new(
        $"{Environment.MachineName}:{Environment.ProcessId}:cloud-import",
        TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("CloudImportWorker:PollIntervalSeconds", 5), 1, 300)),
        TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue("CloudImportWorker:LeaseMinutes", 10), 1, 60)),
        Math.Clamp(configuration.GetValue("CloudImportWorker:MaximumItemsPerRun", 100), 1, 500),
        Math.Clamp(configuration.GetValue<long>("CloudImportWorker:MaximumObjectBytes", 67_108_864), 1, 67_108_864),
        configuration.GetSection("CloudImportWorker:AllowedHosts").Get<string[]>() ?? []);
}

public sealed class CloudImportExecutionWorker(
    IServiceScopeFactory scopes,
    IHttpClientFactory httpClientFactory,
    CloudImportWorkerOptions options,
    ILogger<CloudImportExecutionWorker> logger) : BackgroundService
{
    public const string HttpClientName = "IntegrationCloudImport";
    private const string ProviderCode = "cloud-storage";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Cloud Import integration worker {WorkerId} started.", options.WorkerId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<ICloudImportRepository>();
                var watch = await repository.ClaimDueWatchAsync(options.WorkerId, options.LeaseDuration, stoppingToken);
                if (watch is null)
                {
                    await Task.Delay(options.PollInterval, stoppingToken);
                    continue;
                }
                await ProcessAsync(scope.ServiceProvider, watch, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                logger.LogError("Cloud Import worker loop failed with {ErrorType}.",
                    IntegrationFailure.ErrorType(exception));
                await Task.Delay(options.PollInterval, stoppingToken);
            }
        }
    }

    private async ValueTask ProcessAsync(IServiceProvider services, CloudImportWatch watch, CancellationToken ct)
    {
        var executions = services.GetRequiredService<IIntegrationExecutionRepository>();
        var cloud = services.GetRequiredService<ICloudImportRepository>();
        var audit = services.GetRequiredService<IAuditTrail>();
        var notifications = services.GetRequiredService<IUserNotificationPublisher>();
        var notificationInbox = services.GetRequiredService<IUserNotificationRepository>();
        var executionId = Guid.NewGuid();
        var attempt = watch.FailureCount + 1;
        var trigger = watch.FailureCount > 0 ? IntegrationExecutionTrigger.Retry : IntegrationExecutionTrigger.Schedule;
        var startedAt = DateTimeOffset.UtcNow;
        await executions.StartAsync(new(executionId, watch.TenantId, ProviderCode, "CloudImportWatch",
            watch.WatchId, trigger, attempt, IntegrationRetryPolicy.DefaultMaximumAttempts,
            options.WorkerId, startedAt), ct);
        await audit.AppendAsync(Event(watch, executionId, AuditAction.IntegrationExecutionStarted, true, null,
            new Dictionary<string, string> { ["attempt"] = attempt.ToString(), ["trigger"] = trigger.ToString() }), ct);

        var discovered = 0;
        var succeeded = 0;
        var skipped = 0;
        var failed = 0;
        string? cursor = watch.ContinuationCursor;
        try
        {
            var connector = await cloud.FindConnectorAsync(watch.TenantId, watch.ConnectorId, ct)
                ?? throw new IntegrationExecutionException("ConnectorMissing", "Cloud Import connector no longer exists.");
            if (!connector.IsEnabled)
                throw new IntegrationExecutionException("ConnectorDisabled", "Cloud Import connector is disabled.");
            var page = await LoadCatalogAsync(services, connector, watch.Prefix, cursor, ct);
            cursor = page.NextCursor;
            discovered = page.Items.Count;
            foreach (var item in page.Items)
            {
                var fingerprint = CloudImportSourceFingerprint.Create(
                    connector.ConnectorId, item.Key, item.SizeBytes, item.UpdatedAt, item.Sha256);
                var itemId = Guid.NewGuid();
                var itemStarted = DateTimeOffset.UtcNow;
                if (await executions.HasSucceededItemAsync(watch.TenantId, ProviderCode, watch.WatchId, fingerprint, ct))
                {
                    skipped++;
                    await executions.RecordItemAsync(Item(itemId, executionId, watch, item, fingerprint,
                        IntegrationExecutionItemStatus.Skipped, null, null, null, itemStarted), ct);
                    continue;
                }
                await executions.RecordItemAsync(Item(itemId, executionId, watch, item, fingerprint,
                    IntegrationExecutionItemStatus.Processing, null, null, null, itemStarted, false), ct);
                try
                {
                    var result = await IngestAsync(services, connector, watch, item, fingerprint, ct);
                    if (result.Skipped) skipped++; else succeeded++;
                    await executions.RecordItemAsync(Item(itemId, executionId, watch, item, fingerprint,
                        result.Skipped ? IntegrationExecutionItemStatus.Skipped : IntegrationExecutionItemStatus.Succeeded,
                        result.SessionId, null, null, itemStarted), ct);
                    await audit.AppendAsync(Event(watch, executionId, AuditAction.IntegrationItemDelivered, true, null,
                        new Dictionary<string, string>
                        {
                            ["sourceFingerprint"] = fingerprint,
                            ["captureSessionId"] = result.SessionId.ToString(),
                            ["deduplicated"] = result.Skipped.ToString()
                        }), ct);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failed++;
                    var safeDetail = IntegrationFailure.SafeDetail("Cloud import item ingestion", exception);
                    await executions.RecordItemAsync(Item(itemId, executionId, watch, item, fingerprint,
                        IntegrationExecutionItemStatus.Failed, null, ErrorCode(exception), safeDetail, itemStarted), ct);
                    logger.LogWarning("Cloud Import item failed in execution {ExecutionId} with {ErrorType}.",
                        executionId, IntegrationFailure.ErrorType(exception));
                }
            }

            var hasMore = !string.IsNullOrWhiteSpace(cursor) &&
                !cursor.StartsWith("google-change:", StringComparison.Ordinal);
            if (failed > 0)
            {
                await FailAsync(executions, cloud, audit, notifications, watch, executionId, attempt, discovered, succeeded,
                    skipped, failed, cursor, "CloudImportItemsFailed", $"{failed} object(s) failed.", ct);
                return;
            }

            var completedAt = DateTimeOffset.UtcNow;
            var status = IntegrationExecutionStatus.Succeeded;
            await executions.CompleteAsync(new(executionId, watch.TenantId, status, discovered, succeeded, skipped,
                0, cursor, null, null, null, completedAt), ct);
            await cloud.CompleteWatchRunAsync(watch.TenantId, watch.WatchId, options.WorkerId, executionId, true, hasMore,
                cursor, null, hasMore ? completedAt : completedAt.AddMinutes(watch.IntervalMinutes), ct);
            await TryResolveAsync(notificationInbox, watch, ct);
            await audit.AppendAsync(Event(watch, executionId, AuditAction.IntegrationExecutionCompleted, true, null,
                Counts(discovered, succeeded, skipped, 0)), ct);
            if (!hasMore && discovered > 0)
                await TryPublishAsync(notifications, new(
                    watch.TenantId, watch.UpdatedBy, null, "CloudImportCompleted",
                     "IntegrationExecution", executionId.ToString(), UserNotificationSeverity.Info,
                     "Cloud import completed",
                     $"{watch.Name}: the final batch imported {succeeded} and skipped {skipped}.",
                    "/cloud-import", false, $"CloudImportCompleted:{executionId}:{watch.UpdatedBy}",
                    Payload: Counts(discovered, succeeded, skipped, 0)), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            await FailAsync(executions, cloud, audit, notifications, watch, executionId, attempt, discovered, succeeded,
                skipped, Math.Max(failed, 1), cursor, ErrorCode(exception),
                IntegrationFailure.SafeDetail("Cloud import", exception), ct);
        }
    }

    private async ValueTask FailAsync(
        IIntegrationExecutionRepository executions, ICloudImportRepository cloud, IAuditTrail audit,
        IUserNotificationPublisher notifications,
        CloudImportWatch watch, Guid executionId, int attempt, int discovered, int succeeded, int skipped,
        int failed, string? cursor, string errorCode, string errorMessage, CancellationToken ct)
    {
        var completedAt = DateTimeOffset.UtcNow;
        var deadLettered = attempt >= IntegrationRetryPolicy.DefaultMaximumAttempts;
        var delay = IntegrationRetryPolicy.DelayForAttempt(attempt);
        var nextRetry = deadLettered ? (DateTimeOffset?)null : completedAt.Add(delay);
        await executions.CompleteAsync(new(executionId, watch.TenantId,
            deadLettered ? IntegrationExecutionStatus.DeadLettered : IntegrationExecutionStatus.RetryScheduled,
            discovered, succeeded, skipped, failed, cursor, errorCode, errorMessage, nextRetry, completedAt), ct);
        await cloud.CompleteWatchRunAsync(watch.TenantId, watch.WatchId, options.WorkerId, executionId, false, false,
            cursor, errorMessage, nextRetry ?? completedAt.AddMinutes(watch.IntervalMinutes), ct);
        await audit.AppendAsync(Event(watch, executionId, AuditAction.IntegrationExecutionFailed, false,
            errorMessage, new Dictionary<string, string>
            {
                ["errorCode"] = errorCode,
                ["attempt"] = attempt.ToString(),
                ["deadLettered"] = deadLettered.ToString()
            }), ct);
        if (deadLettered)
            await TryPublishAsync(notifications, new(
                watch.TenantId, watch.UpdatedBy, null, "CloudImportFailed",
                "CloudImportWatch", watch.WatchId.ToString(), UserNotificationSeverity.Urgent,
                "Cloud import needs your attention",
                $"{watch.Name}: {failed} item(s) failed. {errorMessage}",
                "/cloud-import", true, $"CloudImportFailed:{executionId}:{watch.UpdatedBy}",
                Payload: new Dictionary<string, string>(Counts(discovered, succeeded, skipped, failed))
                {
                    ["errorCode"] = errorCode
                }), ct);
    }

    private async ValueTask TryPublishAsync(
        IUserNotificationPublisher publisher,
        PublishUserNotificationCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            await publisher.PublishAsync(command, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogError("Cloud Import notification {EventType} could not be recorded for execution {ExecutionId}; {ErrorType}.",
                command.EventType, command.EntityId, IntegrationFailure.ErrorType(exception));
        }
    }

    private async ValueTask TryResolveAsync(
        IUserNotificationRepository repository,
        CloudImportWatch watch,
        CancellationToken cancellationToken)
    {
        try
        {
            await repository.ResolveEntityAsync(
                watch.TenantId, "CloudImportWatch", watch.WatchId.ToString(), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogError("Resolved Cloud Import alerts could not be closed for watch {WatchId}; {ErrorType}.",
                watch.WatchId, IntegrationFailure.ErrorType(exception));
        }
    }

    private async ValueTask<CatalogPage> LoadCatalogAsync(
        IServiceProvider services, CloudImportConnector connector, string watchPrefix, string? cursor,
        CancellationToken ct)
    {
        if (connector.ProviderType == "GoogleDrive")
            return await LoadGoogleDrivePageAsync(services, connector, watchPrefix, cursor, ct);
        ValidateUri(connector.CatalogUri, options.AllowedHosts, "CatalogUriInvalid");
        var prefix = string.Join('/', new[] { connector.RootPrefix.Trim('/'), watchPrefix.Trim('/') }
            .Where(value => value.Length > 0));
        var separator = connector.CatalogUri.Contains('?') ? '&' : '?';
        var uri = new Uri(connector.CatalogUri + separator +
            $"prefix={Uri.EscapeDataString(prefix)}&cursor={Uri.EscapeDataString(cursor ?? string.Empty)}&limit={options.MaximumItemsPerRun}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        await AuthorizeAsync(services, connector, request, ct);
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new IntegrationExecutionException("CatalogRejected", $"Cloud catalog returned HTTP {(int)response.StatusCode}.");
        var page = await response.Content.ReadFromJsonAsync<CatalogPage>(cancellationToken: ct)
            ?? throw new IntegrationExecutionException("CatalogInvalid", "Cloud catalog response is empty.");
        if (page.Items.Count > options.MaximumItemsPerRun)
            throw new IntegrationExecutionException("CatalogItemLimitExceeded", "Cloud catalog returned too many objects.");
        foreach (var item in page.Items) ValidateItem(item, false);
        return page;
    }

    private async ValueTask<IngestResult> IngestAsync(
        IServiceProvider services, CloudImportConnector connector, CloudImportWatch watch,
        CatalogItem item, string fingerprint, CancellationToken ct)
    {
        var capture = services.GetRequiredService<ICaptureRepository>();
        var documentTypes = services.GetRequiredService<IDocumentTypeRepository>();
        var workflows = services.GetRequiredService<IWorkflowRepository>();
        var objectStore = services.GetRequiredService<IEncryptedObjectStore>();
        var jobs = services.GetRequiredService<IDocumentJobQueue>();
        var profile = await capture.FindProfileAsync(watch.TenantId, watch.CaptureProfileId, ct)
            ?? throw new IntegrationExecutionException("CaptureProfileMissing", "Capture Profile no longer exists.");
        if (!profile.IsEnabled)
            throw new IntegrationExecutionException("CaptureProfileDisabled", "Capture Profile is disabled.");
        var documentType = await documentTypes.FindAsync(watch.TenantId, profile.DocumentTypeId, ct)
            ?? throw new IntegrationExecutionException("DocumentTypeMissing", "Capture Document Type no longer exists.");
        int? workflowVersion = null;
        if (profile.WorkflowId is Guid workflowId)
            workflowVersion = (await workflows.ListDocumentTypeAssignmentsAsync(watch.TenantId, profile.DocumentTypeId, ct))
                .Where(value => value.WorkflowId == workflowId).Select(value => (int?)value.WorkflowVersionNumber)
                .SingleOrDefault();

        var sessionId = Guid.NewGuid();
        var token = CaptureSecurity.CreateAgentToken();
        var sourceName = CleanName(item.Name, 255);
        var relativePath = CleanRelativePath($"cloud/{connector.ConnectorId:N}/{item.Key}");
        var source = await capture.CreateSourceSessionAsync(new(sessionId, watch.TenantId,
            profile with { SourceKind = CaptureSourceKind.Api }, documentType.RowVersion, workflowVersion,
            watch.UpdatedBy, CaptureSecurity.HashAgentToken(token), 1, DateTimeOffset.UtcNow.AddHours(1)),
            new(fingerprint, sourceName, relativePath, null), ct);
        if (!source.UploadRequired) return new(source.Session.SessionId, true);

        if (connector.ProviderType != "GoogleDrive")
            ValidateUri(item.DownloadUri, options.AllowedHosts, "DownloadUriInvalid");
        using var request = new HttpRequestMessage(HttpMethod.Get, item.DownloadUri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(item.MediaType));
        await AuthorizeAsync(services, connector, request, ct);
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new IntegrationExecutionException("ObjectFetchRejected", $"Cloud object returned HTTP {(int)response.StatusCode}.");
        if (response.Content.Headers.ContentLength is null or <= 0 ||
            response.Content.Headers.ContentLength > options.MaximumObjectBytes)
            throw new IntegrationExecutionException("ObjectSizeInvalid", "Cloud object size is missing or exceeds the configured limit.");

        var objectKey = CaptureObjectKey.Create(watch.TenantId, source.Session.SessionId, Guid.NewGuid());
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var stored = await objectStore.PutAsync(watch.TenantId, objectKey, stream, ct);
        if (stored.PlaintextSizeBytes != item.SizeBytes ||
            (!string.IsNullOrWhiteSpace(item.Sha256) &&
             !stored.PlaintextSha256.Equals(item.Sha256, StringComparison.OrdinalIgnoreCase)))
        {
            await objectStore.DeleteAsync(watch.TenantId, objectKey, CancellationToken.None);
            throw new IntegrationExecutionException("ObjectIntegrityMismatch", "Cloud object size or SHA-256 changed during intake.");
        }
        try
        {
            var committed = await capture.CommitPageAsync(new(Guid.NewGuid(), source.Session.SessionId,
                watch.TenantId, 1, CleanName(item.Name, 512), item.MediaType, stored.StorageId,
                stored.ObjectKey, stored.EncryptionKeyId, stored.PlaintextSizeBytes,
                stored.CiphertextSizeBytes, stored.PlaintextSha256, DateTimeOffset.UtcNow), ct);
            if (committed.AlreadyExisted)
                await objectStore.DeleteAsync(watch.TenantId, objectKey, CancellationToken.None);
        }
        catch
        {
            await objectStore.DeleteAsync(watch.TenantId, objectKey, CancellationToken.None);
            throw;
        }

        var queued = await capture.QueueSessionAsync(watch.TenantId, source.Session.SessionId, 1, null, ct);
        await jobs.EnqueueAsync(new(Guid.NewGuid(), queued.TenantId, queued.InitiatedBy,
            DocumentJobType.BatchScanImport, queued.SessionId.ToString("N"), null,
            new Dictionary<string, string>
            {
                ["captureSessionId"] = queued.SessionId.ToString()
            }, DateTimeOffset.UtcNow, Priority: 25), ct);
        return new(queued.SessionId, source.AlreadyExisted);
    }

    private async ValueTask AuthorizeAsync(
        IServiceProvider services, CloudImportConnector connector, HttpRequestMessage request, CancellationToken ct)
    {
        if (connector.AuthenticationMode == "None") return;
        var resolver = services.GetRequiredService<ISecretValueResolver>();
        var secret = connector.SecretReference is null
            ? null : await resolver.ResolveAsync(connector.TenantId, connector.SecretReference, ct);
        if (string.IsNullOrWhiteSpace(secret))
            throw new IntegrationExecutionException("CredentialUnavailable", "Cloud connector credential is unavailable.");
        if (connector.AuthenticationMode == "OAuth2")
        {
            var credential = GoogleDriveOAuthCredential.Parse(secret);
            using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = credential.ClientId, ["client_secret"] = credential.ClientSecret,
                    ["refresh_token"] = credential.RefreshToken, ["grant_type"] = "refresh_token"
                })
            };
            using var tokenResponse = await httpClientFactory.CreateClient(HttpClientName)
                .SendAsync(tokenRequest, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!tokenResponse.IsSuccessStatusCode)
                throw new IntegrationExecutionException("OAuthTokenRejected", $"Google OAuth returned HTTP {(int)tokenResponse.StatusCode}.");
            var token = await tokenResponse.Content.ReadFromJsonAsync<OAuthTokenResponse>(cancellationToken: ct);
            if (string.IsNullOrWhiteSpace(token?.AccessToken))
                throw new IntegrationExecutionException("OAuthTokenInvalid", "Google OAuth returned an invalid access token.");
            request.Headers.Authorization = new("Bearer", token.AccessToken);
        }
        else if (connector.AuthenticationMode == "Bearer") request.Headers.Authorization = new("Bearer", secret);
        else request.Headers.TryAddWithoutValidation(connector.AuthenticationHeader!, secret);
    }

    private void ValidateItem(CatalogItem item, bool googleDrive)
    {
        if (string.IsNullOrWhiteSpace(item.Key) || item.Key.Length > 1000 ||
            string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 512 ||
            item.SizeBytes <= 0 || item.SizeBytes > options.MaximumObjectBytes ||
            item.MediaType is not ("application/pdf" or "image/jpeg" or "image/png" or "image/tiff") ||
            (!string.IsNullOrWhiteSpace(item.Sha256) &&
             (item.Sha256.Length != 64 || item.Sha256.Any(value => !Uri.IsHexDigit(value)))))
            throw new IntegrationExecutionException("CatalogItemInvalid", "Cloud catalog returned an invalid object.");
        if (googleDrive)
        {
            if (!Uri.TryCreate(item.DownloadUri, UriKind.Absolute, out var googleUri) ||
                googleUri.Scheme != Uri.UriSchemeHttps || googleUri.Host != "www.googleapis.com")
                throw new IntegrationExecutionException("DownloadUriInvalid", "Google Drive download URI is invalid.");
            return;
        }
        if (!Uri.TryCreate(item.DownloadUri, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new IntegrationExecutionException("DownloadUriInvalid", "Cloud object download URI is invalid.");
        ValidateUri(item.DownloadUri, options.AllowedHosts, "DownloadUriInvalid");
    }

    private async ValueTask<CatalogPage> LoadGoogleDrivePageAsync(IServiceProvider services,
        CloudImportConnector connector, string watchFolderId, string? cursor, CancellationToken ct)
    {
        var folderId = string.IsNullOrWhiteSpace(watchFolderId) ? connector.RootPrefix : watchFolderId;
        folderId = string.IsNullOrWhiteSpace(folderId) ? "root" : folderId.Trim();
        if (folderId.Length > 256 || folderId.Any(character => !(char.IsLetterOrDigit(character) || character is '-' or '_')))
            throw new IntegrationExecutionException("GoogleDriveFolderInvalid", "Google Drive folder ID is invalid.");
        if (cursor?.StartsWith("google-change:", StringComparison.Ordinal) == true ||
            cursor?.StartsWith("google-change-page:", StringComparison.Ordinal) == true)
            return await LoadGoogleDriveChangesAsync(services, connector, folderId, cursor, ct);

        var pageToken = cursor?.StartsWith("google-list:", StringComparison.Ordinal) == true
            ? cursor["google-list:".Length..] : null;
        var query = $"'{folderId}' in parents and trashed=false";
        var uri = "https://www.googleapis.com/drive/v3/files" +
            $"?q={Uri.EscapeDataString(query)}&pageSize={options.MaximumItemsPerRun}" +
            "&supportsAllDrives=true&includeItemsFromAllDrives=true&orderBy=folder,name" +
            "&fields=nextPageToken,files(id,name,mimeType,size,modifiedTime,md5Checksum,capabilities(canDownload))" +
            (string.IsNullOrWhiteSpace(pageToken) ? string.Empty : $"&pageToken={Uri.EscapeDataString(pageToken)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        await AuthorizeAsync(services, connector, request, ct);
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new IntegrationExecutionException("GoogleDriveRejected", $"Google Drive returned HTTP {(int)response.StatusCode}.");
        var page = await response.Content.ReadFromJsonAsync<GoogleDriveFilePage>(cancellationToken: ct)
            ?? throw new IntegrationExecutionException("GoogleDriveInvalid", "Google Drive returned an empty response.");
        var items = (page.Files ?? [])
            .Where(file => file.Capabilities?.CanDownload == true &&
                (file.MimeType is "application/pdf" or "image/jpeg" or "image/png" or "image/tiff") &&
                long.TryParse(file.Size, out var size) && size is > 0 && size <= options.MaximumObjectBytes)
            .Select(file => new CatalogItem(file.Id, file.Name, long.Parse(file.Size!), file.MimeType,
                file.ModifiedTime,
                $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(file.Id)}?alt=media&supportsAllDrives=true"))
            .ToArray();
        foreach (var item in items) ValidateItem(item, true);
        if (!string.IsNullOrWhiteSpace(page.NextPageToken))
            return new(items, $"google-list:{page.NextPageToken}");

        using var startRequest = new HttpRequestMessage(HttpMethod.Get,
            "https://www.googleapis.com/drive/v3/changes/startPageToken?supportsAllDrives=true");
        await AuthorizeAsync(services, connector, startRequest, ct);
        using var startResponse = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(startRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!startResponse.IsSuccessStatusCode)
            throw new IntegrationExecutionException("GoogleDriveChangeTokenRejected",
                $"Google Drive change token returned HTTP {(int)startResponse.StatusCode}.");
        var start = await startResponse.Content.ReadFromJsonAsync<GoogleDriveStartPageToken>(cancellationToken: ct);
        if (string.IsNullOrWhiteSpace(start?.StartPageToken))
            throw new IntegrationExecutionException("GoogleDriveChangeTokenInvalid", "Google Drive returned an invalid change token.");
        return new(items, $"google-change:{start.StartPageToken}");
    }

    private async ValueTask<CatalogPage> LoadGoogleDriveChangesAsync(IServiceProvider services,
        CloudImportConnector connector, string folderId, string cursor, CancellationToken ct)
    {
        var prefix = cursor.StartsWith("google-change-page:", StringComparison.Ordinal)
            ? "google-change-page:" : "google-change:";
        var pageToken = cursor[prefix.Length..];
        var uri = "https://www.googleapis.com/drive/v3/changes" +
            $"?pageToken={Uri.EscapeDataString(pageToken)}&pageSize={options.MaximumItemsPerRun}" +
            "&supportsAllDrives=true&includeItemsFromAllDrives=true&includeRemoved=true" +
            "&fields=nextPageToken,newStartPageToken,changes(fileId,removed,file(id,name,mimeType,size,modifiedTime,parents,trashed,capabilities(canDownload)))";
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        await AuthorizeAsync(services, connector, request, ct);
        using var response = await httpClientFactory.CreateClient(HttpClientName)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new IntegrationExecutionException("GoogleDriveChangesRejected", $"Google Drive changes returned HTTP {(int)response.StatusCode}.");
        var page = await response.Content.ReadFromJsonAsync<GoogleDriveChangePage>(cancellationToken: ct)
            ?? throw new IntegrationExecutionException("GoogleDriveChangesInvalid", "Google Drive returned an empty changes response.");
        var items = (page.Changes ?? [])
            .Where(change => !change.Removed && change.File is { Trashed: false } file &&
                file.Parents?.Contains(folderId, StringComparer.Ordinal) == true && file.Capabilities?.CanDownload == true &&
                (file.MimeType is "application/pdf" or "image/jpeg" or "image/png" or "image/tiff") &&
                long.TryParse(file.Size, out var size) && size is > 0 && size <= options.MaximumObjectBytes)
            .Select(change => change.File!)
            .Select(file => new CatalogItem(file.Id, file.Name, long.Parse(file.Size!), file.MimeType,
                file.ModifiedTime,
                $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(file.Id)}?alt=media&supportsAllDrives=true"))
            .ToArray();
        foreach (var item in items) ValidateItem(item, true);
        var next = !string.IsNullOrWhiteSpace(page.NextPageToken)
            ? $"google-change-page:{page.NextPageToken}"
            : !string.IsNullOrWhiteSpace(page.NewStartPageToken)
                ? $"google-change:{page.NewStartPageToken}"
                : throw new IntegrationExecutionException("GoogleDriveChangesCursorMissing", "Google Drive omitted the next change token.");
        return new(items, next);
    }

    private static void ValidateUri(string value, IReadOnlyList<string> allowedHosts, string code)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment) ||
            !allowedHosts.Any(pattern => pattern.StartsWith("*.", StringComparison.Ordinal)
                ? uri.Host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase) && uri.Host.Length > pattern.Length - 1
                : uri.Host.Equals(pattern, StringComparison.OrdinalIgnoreCase)))
            throw new IntegrationExecutionException(code, "Remote host is not on the Cloud Import allow-list.");
    }

    private static RecordIntegrationExecutionItemCommand Item(
        Guid itemId, Guid executionId, CloudImportWatch watch, CatalogItem item, string fingerprint,
        IntegrationExecutionItemStatus status, Guid? sessionId, string? errorCode, string? errorMessage,
        DateTimeOffset startedAt, bool completed = true) => new(itemId, executionId, watch.TenantId,
        ProviderCode, watch.WatchId, item.Key, fingerprint, status, sessionId, errorCode, errorMessage,
        startedAt, completed ? DateTimeOffset.UtcNow : null);

    private static AuditEvent Event(
        CloudImportWatch watch, Guid executionId, string action, bool succeeded, string? error,
        IReadOnlyDictionary<string, string> metadata) => new(Guid.NewGuid(), watch.TenantId, watch.UpdatedBy,
        action, "IntegrationExecution", executionId.ToString(), succeeded, error,
        new Dictionary<string, string>(metadata) { ["provider"] = ProviderCode, ["watchId"] = watch.WatchId.ToString() },
        DateTimeOffset.UtcNow);

    private static Dictionary<string, string> Counts(int discovered, int succeeded, int skipped, int failed) => new()
    {
        ["discovered"] = discovered.ToString(), ["succeeded"] = succeeded.ToString(),
        ["skipped"] = skipped.ToString(), ["failed"] = failed.ToString()
    };
    private static string ErrorCode(Exception exception) => exception is IntegrationExecutionException known
        ? known.Code : exception.GetType().Name;
    private static string CleanName(string value, int maximum)
    {
        var cleaned = Path.GetFileName(value.Trim()).Replace('\0', '-').Trim();
        if (cleaned.Length == 0) cleaned = "cloud-object";
        return cleaned[..Math.Min(cleaned.Length, maximum)];
    }
    private static string CleanRelativePath(string value)
    {
        var cleaned = value.Replace('\\', '/').Replace("..", "_").Trim('/');
        return cleaned[..Math.Min(cleaned.Length, 1000)];
    }

    private sealed record CatalogItem(string Key, string Name, long SizeBytes, string MediaType,
        DateTimeOffset? UpdatedAt, string DownloadUri, string? Sha256 = null);
    private sealed record CatalogPage(IReadOnlyList<CatalogItem> Items, string? NextCursor);
    private sealed record GoogleDriveFile(string Id, string Name, string MimeType, string? Size,
        DateTimeOffset? ModifiedTime, string? Md5Checksum, GoogleDriveCapabilities? Capabilities,
        IReadOnlyList<string>? Parents = null, bool Trashed = false);
    private sealed record GoogleDriveCapabilities(bool CanDownload);
    private sealed record GoogleDriveFilePage(IReadOnlyList<GoogleDriveFile>? Files, string? NextPageToken);
    private sealed record GoogleDriveStartPageToken(string? StartPageToken);
    private sealed record GoogleDriveChange(string FileId, bool Removed, GoogleDriveFile? File);
    private sealed record GoogleDriveChangePage(IReadOnlyList<GoogleDriveChange>? Changes,
        string? NextPageToken, string? NewStartPageToken);
    private sealed record OAuthTokenResponse([property: System.Text.Json.Serialization.JsonPropertyName("access_token")] string? AccessToken);
    private sealed record IngestResult(Guid SessionId, bool Skipped);
    private sealed class IntegrationExecutionException(string code, string message) : InvalidOperationException(message)
    {
        public string Code { get; } = code;
    }
}

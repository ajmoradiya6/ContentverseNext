using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;

namespace Contentverse.Worker.Integration;

public sealed class HubSpotDocumentLinkWorker(
    IServiceScopeFactory scopeFactory, IHttpClientFactory httpClientFactory,
    HubSpotWorkerOptions options, ILogger<HubSpotDocumentLinkWorker> logger) : BackgroundService
{
    public const string HttpClientName = "HubSpotIntegration";
    private readonly string _workerId = $"{Environment.MachineName}:{Environment.ProcessId}:hubspot";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("HubSpot document link worker {WorkerId} started.", _workerId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<IHubSpotDocumentLinkRepository>();
                var link = await repository.ClaimDueAsync(_workerId, TimeSpan.FromMinutes(options.LeaseMinutes),
                    DateTimeOffset.UtcNow, stoppingToken);
                if (link is null)
                {
                    var statusLink = await repository.ClaimStatusSyncDueAsync(_workerId,
                        TimeSpan.FromMinutes(options.LeaseMinutes), DateTimeOffset.UtcNow, stoppingToken);
                    if (statusLink is not null)
                    {
                        await SynchronizeStatusAsync(scope.ServiceProvider, statusLink, stoppingToken);
                        continue;
                    }
                    await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), stoppingToken);
                    continue;
                }
                await PublishAsync(scope.ServiceProvider, link, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                logger.LogError("HubSpot document link polling failed with {ErrorType}.",
                    IntegrationFailure.ErrorType(exception));
                await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), stoppingToken);
            }
        }
    }

    private async ValueTask PublishAsync(IServiceProvider services, HubSpotDocumentLink link, CancellationToken ct)
    {
        var links = services.GetRequiredService<IHubSpotDocumentLinkRepository>();
        try
        {
            var connection = await services.GetRequiredService<IIntegrationConnectionRepository>()
                .FindAsync(link.TenantId, link.ConnectionId, ct)
                ?? throw new InvalidOperationException("HubSpot connection no longer exists.");
            if (connection.Status != IntegrationConnectionStatus.Active ||
                HubSpotSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null ||
                string.IsNullOrWhiteSpace(connection.SecretReference))
                throw new InvalidOperationException("HubSpot connection is inactive or invalid.");
            var secret = await services.GetRequiredService<ISecretValueResolver>()
                .ResolveAsync(link.TenantId, connection.SecretReference, ct);
            if (string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException("HubSpot credential is unavailable.");
            var credential = HubSpotOAuthCredential.Parse(secret);
            using var client = httpClientFactory.CreateClient(HttpClientName);
            var token = await AuthenticateAsync(client, settings, credential, ct);
            var manifest = await services.GetRequiredService<IDocumentContentService>()
                .GetManifestAsync(link.TenantId, link.DocumentId, link.SourceVersionId, ct)
                ?? throw new InvalidOperationException("The governed source version no longer exists.");
            var documentUri = $"{settings.ContentverseBaseUri}/documents/{link.DocumentId:D}";
            var noteId = link.NoteId;
            if (string.IsNullOrWhiteSpace(noteId))
            {
                var marker = $"CV-{link.LinkRequestId:N}";
                var body = $"<p><strong>{WebUtility.HtmlEncode(manifest.Document.Name)}</strong></p>" +
                           $"<p><a href=\"{WebUtility.HtmlEncode(documentUri)}\">Open governed document in Contentverse</a></p>" +
                           $"<p>Workflow: {WebUtility.HtmlEncode(link.StatusSnapshot)}<br>" +
                           $"Document: {link.DocumentId:D}<br>Version: {link.SourceVersionId:D}<br>{marker}</p>";
                using var create = Authorized(HttpMethod.Post,
                    $"{settings.ApiBaseUri}/crm/objects/{settings.ApiVersion}/notes", token);
                create.Content = JsonContent.Create(new
                {
                    properties = new Dictionary<string, string>
                    {
                        ["hs_timestamp"] = DateTimeOffset.UtcNow.ToString("O"),
                        ["hs_note_body"] = body
                    }
                });
                using var createResponse = await client.SendAsync(create, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!createResponse.IsSuccessStatusCode) throw RemoteError("create document note", createResponse, string.Empty);
                var createBody = await IntegrationResponseBody.RequiredAsync(createResponse,
                    ExternalHttpContentReader.ReferenceBodyLimitBytes, "HubSpot note creation", ct);
                using var createJson = JsonDocument.Parse(createBody);
                noteId = createJson.RootElement.GetProperty("id").GetString();
                if (!HubSpotId(noteId)) throw new JsonException("HubSpot note ID was missing.");
                await links.MarkNoteCreatedAsync(link.TenantId, link.LinkRequestId, _workerId,
                    link.Attempt, noteId!, ct);
            }

            var objectType = HubSpotSettings.ApiObjectType(link.RecordType);
            using var associate = Authorized(HttpMethod.Put,
                $"{settings.ApiBaseUri}/crm/objects/{settings.ApiVersion}/notes/{Uri.EscapeDataString(noteId!)}/associations/default/{objectType}/{Uri.EscapeDataString(link.RecordId)}", token);
            using var response = await client.SendAsync(associate, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) throw RemoteError("associate document note", response, string.Empty);
            var nextSyncAt = settings.SynchronizeWorkflowStatus
                ? DateTimeOffset.UtcNow.AddMinutes(settings.StatusSyncIntervalMinutes)
                : DateTimeOffset.UtcNow.AddYears(10);
            await links.MarkPublishedAsync(link.TenantId, link.LinkRequestId, _workerId, link.Attempt,
                noteId!, documentUri, link.StatusSnapshot, nextSyncAt, DateTimeOffset.UtcNow, ct);
            await services.GetRequiredService<IAuditTrail>().AppendAsync(Audit(link,
                AuditAction.HubSpotDocumentLinked, true, null, noteId, documentUri), ct);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or
                                           InvalidOperationException or ArgumentException or TaskCanceledException)
        {
            var terminal = link.Attempt >= link.MaximumAttempts;
            var safeDetail = IntegrationFailure.SafeDetail("HubSpot document publication", exception);
            await links.ScheduleRetryAsync(link.TenantId, link.LinkRequestId, _workerId, link.Attempt,
                "HubSpotPublishFailed", safeDetail,
                DateTimeOffset.UtcNow + IntegrationRetryPolicy.DelayForAttempt(link.Attempt), terminal, ct);
            await services.GetRequiredService<IAuditTrail>().AppendAsync(Audit(link,
                AuditAction.HubSpotDocumentLinkFailed, false, safeDetail, link.NoteId, null), ct);
            logger.LogWarning("HubSpot link request {LinkRequestId} failed on attempt {Attempt} with {ErrorType}.",
                link.LinkRequestId, link.Attempt, IntegrationFailure.ErrorType(exception));
        }
    }

    private async ValueTask SynchronizeStatusAsync(IServiceProvider services, HubSpotDocumentLink link, CancellationToken ct)
    {
        var links = services.GetRequiredService<IHubSpotDocumentLinkRepository>();
        try
        {
            var connection = await services.GetRequiredService<IIntegrationConnectionRepository>()
                .FindAsync(link.TenantId, link.ConnectionId, ct)
                ?? throw new InvalidOperationException("HubSpot connection no longer exists.");
            if (connection.Status != IntegrationConnectionStatus.Active ||
                HubSpotSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null ||
                string.IsNullOrWhiteSpace(connection.SecretReference) || string.IsNullOrWhiteSpace(link.NoteId))
                throw new InvalidOperationException("HubSpot status synchronization is unavailable.");
            if (!settings.SynchronizeWorkflowStatus)
            {
                await links.ScheduleStatusSyncRetryAsync(link.TenantId, link.LinkRequestId, _workerId,
                    DateTimeOffset.UtcNow.AddYears(10), ct);
                return;
            }
            var secret = await services.GetRequiredService<ISecretValueResolver>()
                .ResolveAsync(link.TenantId, connection.SecretReference, ct);
            if (string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException("HubSpot credential is unavailable.");
            using var client = httpClientFactory.CreateClient(HttpClientName);
            var token = await AuthenticateAsync(client, settings, HubSpotOAuthCredential.Parse(secret), ct);
            var workflow = await services.GetRequiredService<Contentverse.Modules.Workflows.IWorkflowRuntimeRepository>()
                .FindForDocumentAsync(link.TenantId, link.DocumentId, ct);
            var snapshot = workflow is null ? "No workflow" :
                $"{workflow.Instance.Status}: {workflow.Instance.CurrentNodeName ?? workflow.Instance.FinalOutcome ?? "Complete"}";
            snapshot = snapshot[..Math.Min(snapshot.Length, 120)];
            if (!string.Equals(snapshot, link.StatusSnapshot, StringComparison.Ordinal))
            {
                var manifest = await services.GetRequiredService<IDocumentContentService>()
                    .GetManifestAsync(link.TenantId, link.DocumentId, link.SourceVersionId, ct)
                    ?? throw new InvalidOperationException("The governed source version no longer exists.");
                var documentUri = link.DocumentUri ?? $"{settings.ContentverseBaseUri}/documents/{link.DocumentId:D}";
                using var update = Authorized(HttpMethod.Patch,
                    $"{settings.ApiBaseUri}/crm/objects/{settings.ApiVersion}/notes/{Uri.EscapeDataString(link.NoteId)}", token);
                update.Content = JsonContent.Create(new
                {
                    properties = new Dictionary<string, string>
                    {
                        ["hs_note_body"] = NoteBody(manifest.Document.Name, documentUri, snapshot, link)
                    }
                });
                using var response = await client.SendAsync(update, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode) throw RemoteError("synchronize workflow status", response, string.Empty);
                await services.GetRequiredService<IAuditTrail>().AppendAsync(Audit(link,
                    AuditAction.HubSpotWorkflowStatusSynchronized, true, null, link.NoteId, documentUri), ct);
            }
            await links.MarkStatusSynchronizedAsync(link.TenantId, link.LinkRequestId, _workerId, snapshot,
                DateTimeOffset.UtcNow.AddMinutes(settings.StatusSyncIntervalMinutes), ct);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or
                                           InvalidOperationException or ArgumentException or TaskCanceledException)
        {
            await links.ScheduleStatusSyncRetryAsync(link.TenantId, link.LinkRequestId, _workerId,
                DateTimeOffset.UtcNow + IntegrationRetryPolicy.DelayForAttempt(Math.Max(1, link.Attempt)), ct);
            logger.LogWarning("HubSpot status synchronization failed for link {LinkRequestId} with {ErrorType}.",
                link.LinkRequestId, IntegrationFailure.ErrorType(exception));
        }
    }

    internal static async ValueTask<string> AuthenticateAsync(HttpClient client, HubSpotSettings settings,
        HubSpotOAuthCredential credential, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.ApiBaseUri}/oauth/v3/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["client_id"] = credential.ClientId,
                ["client_secret"] = credential.ClientSecret, ["refresh_token"] = credential.RefreshToken
            })
        };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw RemoteError("authenticate", response, string.Empty);
        var body = await IntegrationResponseBody.RequiredAsync(response,
            ExternalHttpContentReader.OAuthBodyLimitBytes, "HubSpot OAuth", ct);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("access_token").GetString()
            ?? throw new JsonException("HubSpot OAuth access token was missing.");
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string uri, string token)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }
    private static string NoteBody(string documentName, string documentUri, string status, HubSpotDocumentLink link) =>
        $"<p><strong>{WebUtility.HtmlEncode(documentName)}</strong></p>" +
        $"<p><a href=\"{WebUtility.HtmlEncode(documentUri)}\">Open governed document in Contentverse</a></p>" +
        $"<p>Workflow: {WebUtility.HtmlEncode(status)}<br>" +
        $"Document: {link.DocumentId:D}<br>Version: {link.SourceVersionId:D}<br>CV-{link.LinkRequestId:N}</p>";
    private static bool HubSpotId(string? value) => !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 30 && value.All(char.IsDigit);
    private static HttpRequestException RemoteError(string operation, HttpResponseMessage response, string _) =>
        new($"HubSpot could not {operation} (HTTP {(int)response.StatusCode}).");
    private static AuditEvent Audit(HubSpotDocumentLink link, string action, bool succeeded,
        string? failure, string? noteId, string? documentUri)
    {
        var metadata = new Dictionary<string, string>
        {
            ["documentId"] = link.DocumentId.ToString(), ["linkRequestId"] = link.LinkRequestId.ToString(),
            ["recordType"] = link.RecordType, ["hasRecordId"] = "True",
            ["sourceVersionId"] = link.SourceVersionId.ToString(), ["provider"] = HubSpotSettings.ProviderCode
        };
        if (link.WorkflowInstanceId is Guid workflowInstanceId)
            metadata["workflowInstanceId"] = workflowInstanceId.ToString();
        if (noteId is not null) metadata["noteId"] = noteId;
        if (documentUri is not null) metadata["documentUri"] = documentUri;
        return new(Guid.NewGuid(), link.TenantId, link.CreatedBy, action, "Document", link.DocumentId.ToString(),
            succeeded, failure, metadata, DateTimeOffset.UtcNow);
    }
}

public sealed record HubSpotWorkerOptions(int PollIntervalSeconds, int LeaseMinutes)
{
    public static HubSpotWorkerOptions From(IConfiguration configuration) => new(
        Math.Clamp(configuration.GetValue("HubSpot:PollIntervalSeconds", 10), 2, 300),
        Math.Clamp(configuration.GetValue("HubSpot:LeaseMinutes", 5), 1, 60));
}

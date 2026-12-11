using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;

namespace Contentverse.Worker.Integration;

public sealed class SalesforceDocumentLinkWorker(
    IServiceScopeFactory scopeFactory, IHttpClientFactory httpClientFactory,
    SalesforceWorkerOptions options, ILogger<SalesforceDocumentLinkWorker> logger) : BackgroundService
{
    public const string HttpClientName = "SalesforceIntegration";
    private readonly string _workerId = $"{Environment.MachineName}:{Environment.ProcessId}:salesforce";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Salesforce document link worker {WorkerId} started.", _workerId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<ISalesforceDocumentLinkRepository>();
                var link = await repository.ClaimDueAsync(_workerId, TimeSpan.FromMinutes(options.LeaseMinutes), DateTimeOffset.UtcNow, stoppingToken);
                if (link is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), stoppingToken);
                    continue;
                }
                await PublishAsync(scope.ServiceProvider, link, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                logger.LogError("Salesforce document link polling failed with {ErrorType}.",
                    IntegrationFailure.ErrorType(exception));
                await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), stoppingToken);
            }
        }
    }

    private async ValueTask PublishAsync(IServiceProvider services, SalesforceDocumentLink link, CancellationToken ct)
    {
        var links = services.GetRequiredService<ISalesforceDocumentLinkRepository>();
        try
        {
            var connection = await services.GetRequiredService<IIntegrationConnectionRepository>()
                .FindAsync(link.TenantId, link.ConnectionId, ct)
                ?? throw new InvalidOperationException("Salesforce connection no longer exists.");
            if (connection.Status != IntegrationConnectionStatus.Active ||
                SalesforceSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null ||
                string.IsNullOrWhiteSpace(connection.SecretReference))
                throw new InvalidOperationException("Salesforce connection is inactive or invalid.");
            var secret = await services.GetRequiredService<ISecretValueResolver>()
                .ResolveAsync(link.TenantId, connection.SecretReference, ct);
            if (string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException("Salesforce credential is unavailable.");
            var credential = SalesforceClientCredential.Parse(secret);
            using var client = httpClientFactory.CreateClient(HttpClientName);
            var session = await AuthenticateAsync(client, settings, credential, ct);
            var documents = services.GetRequiredService<IDocumentContentService>();
            var manifest = await documents.GetManifestAsync(link.TenantId, link.DocumentId, link.SourceVersionId, ct)
                ?? throw new InvalidOperationException("The governed source version no longer exists.");
            var artifact = await documents.FindArtifactAsync(link.TenantId, link.DocumentId, link.SourceArtifactId, ct)
                ?? throw new InvalidOperationException("The governed source artifact no longer exists.");
            if (artifact.PlaintextSizeBytes > options.MaximumDocumentBytes)
                throw new InvalidOperationException($"The document exceeds the configured {options.MaximumDocumentBytes} byte Salesforce limit.");
            await using var content = new MemoryStream((int)artifact.PlaintextSizeBytes);
            await documents.CopyArtifactToAsync(artifact, content, ct);
            var title = Path.GetFileNameWithoutExtension(artifact.OriginalFileName);
            if (string.IsNullOrWhiteSpace(title)) title = manifest.Document.Name;
            var marker = $"[CV-{link.LinkRequestId:N}]";
            title = $"{title[..Math.Min(title.Length, 255 - marker.Length - 1)]} {marker}";
            var existing = await FindExistingAsync(client, session, settings.ApiVersion, title, ct);
            if (existing is not null)
            {
                await CompleteAsync(services, links, link, _workerId,
                    existing.Value.VersionId, existing.Value.DocumentId, ct);
                return;
            }
            using var publish = Authorized(HttpMethod.Post,
                $"{session.InstanceUrl}/services/data/{settings.ApiVersion}/sobjects/ContentVersion", session.AccessToken);
            publish.Content = JsonContent.Create(new
            {
                Title = title,
                PathOnClient = Path.GetFileName(artifact.OriginalFileName),
                VersionData = Convert.ToBase64String(content.ToArray()),
                FirstPublishLocationId = link.RecordId,
                Description = $"Contentverse status {link.StatusSnapshot}; document {link.DocumentId:D}; version {link.SourceVersionId:D}"
            });
            using var response = await client.SendAsync(publish, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) throw RemoteError("publish document", response, string.Empty);
            var body = await IntegrationResponseBody.RequiredAsync(response,
                ExternalHttpContentReader.ReferenceBodyLimitBytes, "Salesforce document publish", ct);
            using var json = JsonDocument.Parse(body);
            var versionId = json.RootElement.GetProperty("id").GetString();
            if (!SalesforceId(versionId)) throw new JsonException("Salesforce ContentVersion ID was missing.");
            var created = await ReadContentDocumentIdAsync(client, session, settings.ApiVersion, versionId!, ct);
            await CompleteAsync(services, links, link, _workerId, versionId!, created, ct);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException or ArgumentException or TaskCanceledException)
        {
            var terminal = link.Attempt >= link.MaximumAttempts;
            var safeDetail = IntegrationFailure.SafeDetail("Salesforce document publication", exception);
            await links.ScheduleRetryAsync(link.TenantId, link.LinkRequestId, _workerId, link.Attempt,
                "SalesforcePublishFailed", safeDetail,
                DateTimeOffset.UtcNow + IntegrationRetryPolicy.DelayForAttempt(link.Attempt), terminal, ct);
            await services.GetRequiredService<IAuditTrail>().AppendAsync(Audit(link,
                AuditAction.SalesforceDocumentLinkFailed, false, safeDetail, null, null), ct);
            logger.LogWarning("Salesforce link request {LinkRequestId} failed on attempt {Attempt} with {ErrorType}.",
                link.LinkRequestId, link.Attempt, IntegrationFailure.ErrorType(exception));
        }
    }

    private static async ValueTask CompleteAsync(IServiceProvider services, ISalesforceDocumentLinkRepository links,
        SalesforceDocumentLink link, string workerId, string versionId, string documentId, CancellationToken ct)
    {
        await links.MarkPublishedAsync(link.TenantId, link.LinkRequestId, workerId, link.Attempt,
            versionId, documentId, DateTimeOffset.UtcNow, ct);
        await services.GetRequiredService<IAuditTrail>().AppendAsync(Audit(link,
            AuditAction.SalesforceDocumentLinked, true, null, versionId, documentId), ct);
    }

    internal static async ValueTask<SalesforceSession> AuthenticateAsync(HttpClient client, SalesforceSettings settings,
        SalesforceClientCredential credential, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.LoginBaseUri}/services/oauth2/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_id"] = credential.ClientId, ["client_secret"] = credential.ClientSecret
            })
        };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw RemoteError("authenticate", response, string.Empty);
        var body = await IntegrationResponseBody.RequiredAsync(response,
            ExternalHttpContentReader.OAuthBodyLimitBytes, "Salesforce OAuth", ct);
        using var json = JsonDocument.Parse(body);
        var accessToken = json.RootElement.GetProperty("access_token").GetString();
        var instanceUrl = json.RootElement.GetProperty("instance_url").GetString()?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(accessToken) || !SalesforceSettings.IsTrustedInstanceUri(instanceUrl))
            throw new JsonException("Salesforce OAuth returned an invalid session.");
        return new(accessToken, instanceUrl!);
    }

    private static async ValueTask<(string VersionId, string DocumentId)?> FindExistingAsync(
        HttpClient client, SalesforceSession session, string apiVersion, string title, CancellationToken ct)
    {
        var escapedTitle = title.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);
        var soql = $"SELECT Id, ContentDocumentId FROM ContentVersion WHERE Title = '{escapedTitle}' ORDER BY CreatedDate DESC LIMIT 1";
        using var request = Authorized(HttpMethod.Get,
            $"{session.InstanceUrl}/services/data/{apiVersion}/query?q={Uri.EscapeDataString(soql)}", session.AccessToken);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw RemoteError("check document idempotency", response, string.Empty);
        var body = await IntegrationResponseBody.RequiredAsync(response,
            ExternalHttpContentReader.ReferenceBodyLimitBytes, "Salesforce document idempotency lookup", ct);
        using var json = JsonDocument.Parse(body);
        var records = json.RootElement.GetProperty("records");
        if (records.GetArrayLength() == 0) return null;
        var first = records[0];
        var versionId = first.GetProperty("Id").GetString();
        var documentId = first.GetProperty("ContentDocumentId").GetString();
        return SalesforceId(versionId) && SalesforceId(documentId) ? (versionId!, documentId!) : null;
    }

    private static async ValueTask<string> ReadContentDocumentIdAsync(HttpClient client, SalesforceSession session,
        string apiVersion, string versionId, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get,
            $"{session.InstanceUrl}/services/data/{apiVersion}/sobjects/ContentVersion/{Uri.EscapeDataString(versionId)}?fields=ContentDocumentId", session.AccessToken);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw RemoteError("read published document", response, string.Empty);
        var body = await IntegrationResponseBody.RequiredAsync(response,
            ExternalHttpContentReader.ReferenceBodyLimitBytes, "Salesforce published document lookup", ct);
        using var json = JsonDocument.Parse(body);
        var id = json.RootElement.GetProperty("ContentDocumentId").GetString();
        return SalesforceId(id) ? id! : throw new JsonException("Salesforce ContentDocument ID was missing.");
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string uri, string token)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }
    private static bool SalesforceId(string? value) => value is { Length: 15 or 18 } && value.All(char.IsLetterOrDigit);
    private static HttpRequestException RemoteError(string operation, HttpResponseMessage response, string _) =>
        new($"Salesforce could not {operation} (HTTP {(int)response.StatusCode}).");
    private static AuditEvent Audit(SalesforceDocumentLink link, string action, bool succeeded, string? failure,
        string? versionId, string? documentId)
    {
        var metadata = new Dictionary<string, string>
        {
            ["documentId"] = link.DocumentId.ToString(), ["linkRequestId"] = link.LinkRequestId.ToString(),
            ["recordType"] = link.RecordType, ["hasRecordId"] = "True", ["sourceVersionId"] = link.SourceVersionId.ToString()
        };
        if (link.WorkflowInstanceId is Guid workflowInstanceId)
            metadata["workflowInstanceId"] = workflowInstanceId.ToString();
        if (versionId is not null) metadata["contentVersionId"] = versionId;
        if (documentId is not null) metadata["contentDocumentId"] = documentId;
        return new(Guid.NewGuid(), link.TenantId, link.CreatedBy, action, "Document", link.DocumentId.ToString(),
            succeeded, failure, metadata, DateTimeOffset.UtcNow);
    }
}

public sealed record SalesforceSession(string AccessToken, string InstanceUrl);
public sealed record SalesforceWorkerOptions(int PollIntervalSeconds, int LeaseMinutes, long MaximumDocumentBytes)
{
    public static SalesforceWorkerOptions From(IConfiguration configuration) => new(
        Math.Clamp(configuration.GetValue("Salesforce:PollIntervalSeconds", 10), 2, 300),
        Math.Clamp(configuration.GetValue("Salesforce:LeaseMinutes", 5), 1, 60),
        Math.Clamp(configuration.GetValue("Salesforce:MaximumDocumentBytes", 25L * 1024 * 1024), 1L * 1024 * 1024, 50L * 1024 * 1024));
}

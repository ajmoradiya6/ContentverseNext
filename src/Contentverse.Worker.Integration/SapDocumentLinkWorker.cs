using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;

namespace Contentverse.Worker.Integration;

public sealed class SapDocumentLinkWorker(
    IServiceScopeFactory scopeFactory, IHttpClientFactory httpClientFactory,
    SapWorkerOptions options, ILogger<SapDocumentLinkWorker> logger) : BackgroundService
{
    public const string HttpClientName = "SapIntegration";
    private readonly string _workerId = $"{Environment.MachineName}:{Environment.ProcessId}:sap";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("SAP document link worker {WorkerId} started.", _workerId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<ISapDocumentLinkRepository>();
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
                logger.LogError("SAP document link polling failed with {ErrorType}.",
                    IntegrationFailure.ErrorType(exception));
                await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), stoppingToken);
            }
        }
    }

    private async ValueTask PublishAsync(IServiceProvider services, SapDocumentLink link, CancellationToken ct)
    {
        var links = services.GetRequiredService<ISapDocumentLinkRepository>();
        try
        {
            var connection = await services.GetRequiredService<IIntegrationConnectionRepository>()
                .FindAsync(link.TenantId, link.ConnectionId, ct)
                ?? throw new InvalidOperationException("SAP connection no longer exists.");
            if (connection.Status != IntegrationConnectionStatus.Active ||
                SapSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null ||
                string.IsNullOrWhiteSpace(connection.SecretReference))
                throw new InvalidOperationException("SAP connection is inactive or invalid.");
            var secret = await services.GetRequiredService<ISecretValueResolver>()
                .ResolveAsync(link.TenantId, connection.SecretReference, ct);
            if (string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException("SAP service-account credential is unavailable.");
            var credential = SapServiceCredential.Parse(secret);
            using var client = httpClientFactory.CreateClient(HttpClientName);
            var session = await FetchCsrfSessionAsync(client, settings, credential, ct);
            var documents = services.GetRequiredService<IDocumentContentService>();
            var artifact = await documents.FindArtifactAsync(link.TenantId, link.DocumentId, link.SourceArtifactId, ct)
                ?? throw new InvalidOperationException("The governed source artifact no longer exists.");
            if (artifact.PlaintextSizeBytes > options.MaximumDocumentBytes)
                throw new InvalidOperationException($"The document exceeds the configured {options.MaximumDocumentBytes} byte SAP limit.");
            await using var content = new MemoryStream((int)artifact.PlaintextSizeBytes);
            await documents.CopyArtifactToAsync(artifact, content, ct);
            var fileName = MarkedFileName(artifact.OriginalFileName, link.LinkRequestId);
            var existing = await FindExistingAsync(client, settings, credential, link, fileName, ct);
            if (existing is not null)
            {
                await links.MarkPublishedAsync(link.TenantId, link.LinkRequestId, _workerId, link.Attempt,
                    existing, null, DateTimeOffset.UtcNow, ct);
                await services.GetRequiredService<IAuditTrail>().AppendAsync(Audit(link,
                    AuditAction.SapDocumentLinked, true, null, existing), ct);
                return;
            }
            var target = $"{settings.ServiceBaseUri}/{settings.AttachmentEntityPath}";
            using var request = Authorized(HttpMethod.Post, target, credential);
            request.Headers.TryAddWithoutValidation("X-CSRF-Token", session.Token);
            if (!string.IsNullOrWhiteSpace(session.Cookie)) request.Headers.TryAddWithoutValidation("Cookie", session.Cookie);
            request.Headers.TryAddWithoutValidation("Slug", fileName);
            request.Headers.TryAddWithoutValidation("BusinessObjectTypeName", link.SapObjectType);
            request.Headers.TryAddWithoutValidation("LinkedSAPObjectKey", link.ObjectKey);
            request.Headers.TryAddWithoutValidation("X-Contentverse-Status", link.StatusSnapshot);
            request.Content = new ByteArrayContent(content.ToArray());
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(string.IsNullOrWhiteSpace(artifact.MediaType) ? "application/octet-stream" : artifact.MediaType);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) throw RemoteError("publish attachment", response, string.Empty);
            var body = await IntegrationResponseBody.RequiredAsync(response,
                ExternalHttpContentReader.ReferenceBodyLimitBytes, "SAP attachment publish", ct);
            var location = TrustedLocation(settings.ServiceBaseUri, response.Headers.Location);
            var attachmentId = ExtractAttachmentId(body) ?? location ?? $"contentverse:{link.LinkRequestId:N}";
            await links.MarkPublishedAsync(link.TenantId, link.LinkRequestId, _workerId, link.Attempt,
                attachmentId, location, DateTimeOffset.UtcNow, ct);
            await services.GetRequiredService<IAuditTrail>().AppendAsync(Audit(link,
                AuditAction.SapDocumentLinked, true, null, attachmentId), ct);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException or ArgumentException or TaskCanceledException)
        {
            var terminal = link.Attempt >= link.MaximumAttempts;
            var safeDetail = IntegrationFailure.SafeDetail("SAP document publication", exception);
            await links.ScheduleRetryAsync(link.TenantId, link.LinkRequestId, _workerId, link.Attempt,
                "SapPublishFailed", safeDetail,
                DateTimeOffset.UtcNow + IntegrationRetryPolicy.DelayForAttempt(link.Attempt), terminal, ct);
            await services.GetRequiredService<IAuditTrail>().AppendAsync(Audit(link,
                AuditAction.SapDocumentLinkFailed, false, safeDetail, null), ct);
            logger.LogWarning("SAP link request {LinkRequestId} failed on attempt {Attempt} with {ErrorType}.",
                link.LinkRequestId, link.Attempt, IntegrationFailure.ErrorType(exception));
        }
    }

    internal static async ValueTask<SapCsrfSession> FetchCsrfSessionAsync(HttpClient client, SapSettings settings,
        SapServiceCredential credential, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get,
            $"{settings.ServiceBaseUri}/{settings.AttachmentEntityPath}?$top=1", credential);
        request.Headers.TryAddWithoutValidation("X-CSRF-Token", "Fetch");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw RemoteError("read attachment service", response, string.Empty);
        var token = response.Headers.TryGetValues("X-CSRF-Token", out var tokenValues) ? tokenValues.FirstOrDefault() : null;
        if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException("SAP did not return an X-CSRF-Token.");
        var cookies = response.Headers.TryGetValues("Set-Cookie", out var cookieValues)
            ? string.Join("; ", cookieValues.Select(value => value.Split(';', 2)[0])) : null;
        return new(token, cookies);
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string uri, SapServiceCredential credential)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{credential.Username}:{credential.Password}")));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }
    private static string MarkedFileName(string original, Guid id)
    {
        var extension = Path.GetExtension(original);
        var stem = Path.GetFileNameWithoutExtension(original);
        var marker = $"__CV_{id:N}";
        var maximumStem = Math.Max(1, 255 - extension.Length - marker.Length);
        return $"{stem[..Math.Min(stem.Length, maximumStem)]}{marker}{extension}";
    }
    private static string? ExtractAttachmentId(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement.TryGetProperty("d", out var d) ? d : json.RootElement;
            foreach (var name in new[] { "AttachmentId", "DocumentInfoRecordDocNumber", "DocumentInfoRecordDocument" })
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                    return value.GetString();
            return null;
        }
        catch (JsonException) { return null; }
    }
    private static async ValueTask<string?> FindExistingAsync(HttpClient client, SapSettings settings,
        SapServiceCredential credential, SapDocumentLink link, string fileName, CancellationToken ct)
    {
        static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);
        var filter = $"BusinessObjectTypeName eq '{Escape(link.SapObjectType)}' and LinkedSAPObjectKey eq '{Escape(link.ObjectKey)}' and FileName eq '{Escape(fileName)}'";
        using var request = Authorized(HttpMethod.Get,
            $"{settings.ServiceBaseUri}/{settings.AttachmentEntityPath}?$filter={Uri.EscapeDataString(filter)}&$top=1", credential);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) return null;
        try
        {
            var body = await IntegrationResponseBody.RequiredAsync(response,
                ExternalHttpContentReader.ReferenceBodyLimitBytes, "SAP attachment lookup", ct);
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement.TryGetProperty("d", out var d) ? d : json.RootElement;
            var records = root.TryGetProperty("results", out var results) ? results : root;
            if (records.ValueKind != JsonValueKind.Array || records.GetArrayLength() == 0) return null;
            return ExtractAttachmentId(records[0].GetRawText());
        }
        catch (JsonException) { return null; }
    }
    private static string? TrustedLocation(string serviceBaseUri, Uri? location)
    {
        if (location is null) return null;
        var absolute = location.IsAbsoluteUri ? location : new Uri(new Uri(serviceBaseUri + "/"), location);
        var service = new Uri(serviceBaseUri);
        return absolute.Scheme == Uri.UriSchemeHttps && absolute.Host.Equals(service.Host, StringComparison.OrdinalIgnoreCase)
            ? absolute.ToString() : null;
    }
    private static HttpRequestException RemoteError(string operation, HttpResponseMessage response, string _) =>
        new($"SAP could not {operation} (HTTP {(int)response.StatusCode}).");
    private static AuditEvent Audit(SapDocumentLink link, string action, bool succeeded, string? failure, string? attachmentId)
    {
        var metadata = new Dictionary<string, string>
        {
            ["documentId"] = link.DocumentId.ToString(), ["linkRequestId"] = link.LinkRequestId.ToString(),
            ["logicalObjectType"] = link.LogicalObjectType, ["sapObjectType"] = link.SapObjectType,
            ["hasObjectKey"] = "True", ["sourceVersionId"] = link.SourceVersionId.ToString()
        };
        if (link.WorkflowInstanceId is Guid workflowInstanceId)
            metadata["workflowInstanceId"] = workflowInstanceId.ToString();
        if (attachmentId is not null) metadata["hasAttachmentId"] = "True";
        return new(Guid.NewGuid(), link.TenantId, link.CreatedBy, action, "Document", link.DocumentId.ToString(),
            succeeded, failure, metadata, DateTimeOffset.UtcNow);
    }
}

public sealed record SapCsrfSession(string Token, string? Cookie);
public sealed record SapWorkerOptions(int PollIntervalSeconds, int LeaseMinutes, long MaximumDocumentBytes)
{
    public static SapWorkerOptions From(IConfiguration configuration) => new(
        Math.Clamp(configuration.GetValue("Sap:PollIntervalSeconds", 10), 2, 300),
        Math.Clamp(configuration.GetValue("Sap:LeaseMinutes", 5), 1, 60),
        Math.Clamp(configuration.GetValue("Sap:MaximumDocumentBytes", 25L * 1024 * 1024), 1L * 1024 * 1024, 100L * 1024 * 1024));
}

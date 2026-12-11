using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;

namespace Contentverse.Worker.Integration;

public sealed class AdobeSignExternalSignatureWorker(
    IServiceScopeFactory scopeFactory,
    IHttpClientFactory httpClientFactory,
    AdobeSignWorkerOptions options,
    ILogger<AdobeSignExternalSignatureWorker> logger) : BackgroundService
{
    public const string HttpClientName = "AdobeSignIntegration";
    private readonly string _workerId = $"{Environment.MachineName}:{Environment.ProcessId}:adobe-sign";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Adobe Acrobat Sign external signature worker {WorkerId} started.", _workerId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<IExternalSignatureRepository>();
                var envelope = await repository.ClaimDueAsync(AdobeSignSettings.ProviderCode, _workerId,
                    TimeSpan.FromMinutes(options.LeaseMinutes), DateTimeOffset.UtcNow, stoppingToken);
                if (envelope is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), stoppingToken);
                    continue;
                }
                await ProcessAsync(scope.ServiceProvider, envelope, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                logger.LogError("Adobe Acrobat Sign external signature polling failed with {ErrorType}.",
                    IntegrationFailure.ErrorType(exception));
                await Task.Delay(TimeSpan.FromSeconds(options.PollIntervalSeconds), stoppingToken);
            }
        }
    }

    private async ValueTask ProcessAsync(IServiceProvider services, ExternalSignatureEnvelope envelope, CancellationToken ct)
    {
        var signatures = services.GetRequiredService<IExternalSignatureRepository>();
        try
        {
            var connection = await services.GetRequiredService<IIntegrationConnectionRepository>()
                .FindAsync(envelope.TenantId, envelope.ConnectionId, ct)
                ?? throw new InvalidOperationException("Adobe Acrobat Sign connection no longer exists.");
            if (connection.Status != IntegrationConnectionStatus.Active ||
                AdobeSignSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null ||
                string.IsNullOrWhiteSpace(connection.SecretReference))
                throw new InvalidOperationException("Adobe Acrobat Sign connection is inactive or invalid.");
            var secretValue = await services.GetRequiredService<ISecretValueResolver>()
                .ResolveAsync(envelope.TenantId, connection.SecretReference, ct);
            if (string.IsNullOrWhiteSpace(secretValue))
                throw new InvalidOperationException("Adobe Acrobat Sign credential is unavailable.");
            var credential = AdobeSignOAuthCredential.Parse(secretValue);
            using var client = httpClientFactory.CreateClient(HttpClientName);
            var token = await AcquireTokenAsync(client, settings, credential, ct);

            if (string.IsNullOrWhiteSpace(envelope.ExternalEnvelopeId))
                await SendAsync(services, client, token, settings, envelope, ct);
            else
                await SynchronizeAsync(services, client, token, settings, envelope, ct);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or
                                           InvalidOperationException or ArgumentException or TaskCanceledException)
        {
            var terminal = envelope.Attempt >= envelope.MaximumAttempts;
            await signatures.ScheduleRetryAsync(envelope.EnvelopeRequestId, _workerId,
                RequiredLeaseId(envelope), envelope.Attempt,
                "AdobeSignDeliveryFailed",
                "Adobe Acrobat Sign could not complete the governed signature operation.",
                DateTimeOffset.UtcNow + IntegrationRetryPolicy.DelayForAttempt(envelope.Attempt), terminal, ct);
            logger.LogWarning("Adobe Acrobat Sign agreement {EnvelopeRequestId} failed on attempt {Attempt} with {ErrorType}.",
                envelope.EnvelopeRequestId, envelope.Attempt, IntegrationFailure.ErrorType(exception));
        }
    }

    private async ValueTask SendAsync(IServiceProvider services, HttpClient client, string token,
        AdobeSignSettings settings, ExternalSignatureEnvelope envelope, CancellationToken ct)
    {
        var documents = services.GetRequiredService<IDocumentContentService>();
        var source = await documents.FindArtifactAsync(envelope.TenantId, envelope.DocumentId, envelope.SourceArtifactId, ct)
            ?? throw new InvalidOperationException("The source PDF artifact no longer exists.");
        if (!source.MediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Adobe Acrobat Sign requires a PDF source artifact.");
        if (source.PlaintextSizeBytes > options.MaximumDocumentBytes)
            throw new InvalidOperationException($"The PDF exceeds the configured {options.MaximumDocumentBytes} byte Adobe Sign limit.");

        await using var content = new MemoryStream((int)source.PlaintextSizeBytes);
        await documents.CopyArtifactToAsync(source, content, ct);
        content.Position = 0;
        using var multipart = new MultipartFormDataContent();
        var file = new StreamContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        multipart.Add(file, "File", source.OriginalFileName);
        using var uploadRequest = Authorized(HttpMethod.Post, $"{settings.ApiBaseUri}/api/rest/v6/transientDocuments", token);
        uploadRequest.Content = multipart;
        using var uploadResponse = await client.SendAsync(uploadRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!uploadResponse.IsSuccessStatusCode) throw RemoteError("upload transient document", uploadResponse, string.Empty);
        var uploadBody = await RequiredBodyAsync(uploadResponse, "upload transient document",
            ExternalHttpContentReader.ReferenceBodyLimitBytes, ct);
        using var uploadJson = JsonDocument.Parse(uploadBody);
        var transientId = uploadJson.RootElement.GetProperty("transientDocumentId").GetString();
        if (string.IsNullOrWhiteSpace(transientId)) throw new JsonException("Adobe Sign transient document ID was missing.");

        var participantSets = envelope.Recipients.OrderBy(value => value.RoutingOrder).Select(recipient => new
        {
            memberInfos = new[] { new { email = recipient.Email } },
            order = recipient.RoutingOrder,
            role = "SIGNER"
        }).ToArray();
        var payload = new
        {
            fileInfos = new[] { new { transientDocumentId = transientId } },
            name = envelope.Subject,
            message = envelope.Message,
            participantSetsInfo = participantSets,
            signatureType = "ESIGN",
            state = "IN_PROCESS",
            externalId = new { id = envelope.EnvelopeRequestId.ToString("N") }
        };
        using var agreementRequest = Authorized(HttpMethod.Post, $"{settings.ApiBaseUri}/api/rest/v6/agreements", token);
        agreementRequest.Content = JsonContent.Create(payload);
        using var agreementResponse = await client.SendAsync(agreementRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!agreementResponse.IsSuccessStatusCode) throw RemoteError("create agreement", agreementResponse, string.Empty);
        var agreementBody = await RequiredBodyAsync(agreementResponse, "create agreement",
            ExternalHttpContentReader.ReferenceBodyLimitBytes, ct);
        using var agreementJson = JsonDocument.Parse(agreementBody);
        var agreementId = agreementJson.RootElement.GetProperty("id").GetString();
        if (string.IsNullOrWhiteSpace(agreementId)) throw new JsonException("Adobe Sign agreement ID was missing.");
        await services.GetRequiredService<IExternalSignatureRepository>().MarkSentAsync(
            envelope.EnvelopeRequestId, _workerId, RequiredLeaseId(envelope), envelope.Attempt, agreementId,
            DateTimeOffset.UtcNow.AddMinutes(settings.StatusPollMinutes), ct);
    }

    private async ValueTask SynchronizeAsync(IServiceProvider services, HttpClient client, string token,
        AdobeSignSettings settings, ExternalSignatureEnvelope envelope, CancellationToken ct)
    {
        var agreementUri = $"{settings.ApiBaseUri}/api/rest/v6/agreements/{Uri.EscapeDataString(envelope.ExternalEnvelopeId!)}";
        using var statusRequest = Authorized(HttpMethod.Get, agreementUri, token);
        using var statusResponse = await client.SendAsync(statusRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!statusResponse.IsSuccessStatusCode) throw RemoteError("read agreement", statusResponse, string.Empty);
        var body = await RequiredBodyAsync(statusResponse, "read agreement",
            ExternalHttpContentReader.ReferenceBodyLimitBytes, ct);
        using var statusJson = JsonDocument.Parse(body);
        var remote = statusJson.RootElement.GetProperty("status").GetString()?.ToUpperInvariant();
        var status = remote switch
        {
            "SIGNED" or "APPROVED" => ExternalSignatureStatus.Completed,
            "CANCELLED" or "EXPIRED" or "ABORTED" => ExternalSignatureStatus.Voided,
            _ => ExternalSignatureStatus.Sent
        };
        var repository = services.GetRequiredService<IExternalSignatureRepository>();
        await repository.MarkRemoteStatusAsync(envelope.ConnectionId, envelope.ExternalEnvelopeId!, status,
            remote, DateTimeOffset.UtcNow, _workerId, RequiredLeaseId(envelope), envelope.Attempt, ct);
        if (status != ExternalSignatureStatus.Completed) return;

        var documentService = services.GetRequiredService<IDocumentContentService>();
        var sourceItem = await ExternalSignatureArtifactIngestion.ResolveSourceContentItemAsync(
            documentService, envelope, ct);
        var provenance = $"adobe-sign:{envelope.ExternalEnvelopeId}";
        var recoveredVersionId = await ExternalSignatureArtifactIngestion.FindPreviouslyCommittedReturnAsync(
            documentService, envelope, sourceItem.ContentItemId, provenance, ct);
        if (recoveredVersionId is Guid recovered)
        {
            await repository.MarkReturnedAsync(envelope.EnvelopeRequestId, _workerId,
                RequiredLeaseId(envelope), envelope.Attempt, recovered, DateTimeOffset.UtcNow, ct);
            return;
        }

        var signed = await DownloadAsync(client, token, $"{agreementUri}/combinedDocument",
            options.MaximumDocumentBytes, ct);
        var auditTrail = await DownloadAsync(client, token, $"{agreementUri}/auditTrail",
            options.MaximumDocumentBytes, ct);
        await using var signedStream = new MemoryStream(signed, writable: false);
        await using var auditStream = new MemoryStream(auditTrail, writable: false);
        var returned = await ExternalSignatureArtifactIngestion.CommitReturnAsync(
            documentService, envelope, sourceItem,
            $"Completed Adobe Acrobat Sign agreement {envelope.ExternalEnvelopeId}",
            $"adobe-sign:{envelope.ExternalEnvelopeId}",
            [
                new DocumentArtifactUpload(signedStream, "signed-document.pdf", "application/pdf", DocumentArtifactType.Original),
                new DocumentArtifactUpload(auditStream, "adobe-sign-audit-trail.pdf", "application/pdf", DocumentArtifactType.Other, Ordinal: 1)
            ], ct);
        await repository.MarkReturnedAsync(envelope.EnvelopeRequestId, _workerId,
            RequiredLeaseId(envelope), envelope.Attempt, returned.Version.VersionId, DateTimeOffset.UtcNow, ct);
    }

    internal static async ValueTask<string> AcquireTokenAsync(HttpClient client, AdobeSignSettings settings,
        AdobeSignOAuthCredential credential, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.ApiBaseUri}/oauth/v2/refresh")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = credential.ClientId,
                ["client_secret"] = credential.ClientSecret,
                ["refresh_token"] = credential.RefreshToken
            })
        };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw RemoteError("refresh OAuth token", response, string.Empty);
        var body = await RequiredBodyAsync(response, "refresh OAuth token",
            ExternalHttpContentReader.OAuthBodyLimitBytes, ct);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("access_token").GetString()
            ?? throw new JsonException("Adobe Sign access token was missing.");
    }

    private static async ValueTask<byte[]> DownloadAsync(HttpClient client, string token, string uri,
        long maximumBytes, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get, uri, token);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw RemoteError("download completed artifact", response, string.Empty);
        return await ExternalHttpContentReader.ReadAsByteArrayAsync(response.Content, maximumBytes, ct)
            ?? throw new HttpRequestException("Adobe Acrobat Sign completed artifact exceeded the configured size limit.");
    }

    private static async ValueTask<string> RequiredBodyAsync(HttpResponseMessage response, string operation,
        int maximumBytes, CancellationToken ct) =>
        await ExternalHttpContentReader.ReadAsStringAsync(response.Content, maximumBytes, ct)
        ?? throw new HttpRequestException($"Adobe Acrobat Sign {operation} response exceeded the configured size limit.");

    private static HttpRequestMessage Authorized(HttpMethod method, string uri, string token)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private static HttpRequestException RemoteError(string operation, HttpResponseMessage response, string _) =>
        new($"Adobe Acrobat Sign could not {operation} (HTTP {(int)response.StatusCode}).");

    private static Guid RequiredLeaseId(ExternalSignatureEnvelope envelope) => envelope.LeaseId
        ?? throw new InvalidOperationException("The claimed Adobe Sign agreement has no lease identity.");

}

public sealed record AdobeSignWorkerOptions(int PollIntervalSeconds, int LeaseMinutes, long MaximumDocumentBytes)
{
    public static AdobeSignWorkerOptions From(IConfiguration configuration) => new(
        Math.Clamp(configuration.GetValue("AdobeSign:PollIntervalSeconds", 10), 2, 300),
        Math.Clamp(configuration.GetValue("AdobeSign:LeaseMinutes", 5), 1, 60),
        Math.Clamp(configuration.GetValue("AdobeSign:MaximumDocumentBytes", 25L * 1024 * 1024),
            1L * 1024 * 1024, 100L * 1024 * 1024));
}

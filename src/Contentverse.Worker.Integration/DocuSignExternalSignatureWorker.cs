using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Repository;

namespace Contentverse.Worker.Integration;

public sealed class DocuSignExternalSignatureWorker(
    IServiceScopeFactory scopeFactory,
    IHttpClientFactory httpClientFactory,
    DocuSignWorkerOptions options,
    ILogger<DocuSignExternalSignatureWorker> logger) : BackgroundService
{
    public const string HttpClientName = "DocuSignIntegration";
    private readonly string _workerId = $"{Environment.MachineName}:{Environment.ProcessId}:docusign";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("DocuSign external signature worker {WorkerId} started.", _workerId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var repository = scope.ServiceProvider.GetRequiredService<IExternalSignatureRepository>();
                var envelope = await repository.ClaimDueAsync(DocuSignSettings.ProviderCode, _workerId,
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
                logger.LogError("DocuSign external signature polling failed with {ErrorType}.",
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
            var connections = services.GetRequiredService<IIntegrationConnectionRepository>();
            var connection = await connections.FindAsync(envelope.TenantId, envelope.ConnectionId, ct)
                ?? throw new InvalidOperationException("DocuSign connection no longer exists.");
            if (connection.Status != IntegrationConnectionStatus.Active ||
                DocuSignSettings.Validate(connection.Settings, out var settings).Count > 0 || settings is null ||
                string.IsNullOrWhiteSpace(connection.SecretReference))
                throw new InvalidOperationException("DocuSign connection is inactive or invalid.");
            var secretValue = await services.GetRequiredService<ISecretValueResolver>()
                .ResolveAsync(envelope.TenantId, connection.SecretReference, ct);
            if (string.IsNullOrWhiteSpace(secretValue)) throw new InvalidOperationException("DocuSign credential is unavailable.");
            var credential = DocuSignJwtCredential.Parse(secretValue);
            using var client = httpClientFactory.CreateClient(HttpClientName);
            var token = await AcquireTokenAsync(client, settings, credential, ct);

            if (string.IsNullOrWhiteSpace(envelope.ExternalEnvelopeId))
                await SendAsync(services, client, token, settings, envelope, ct);
            else
                await SynchronizeAsync(services, client, token, settings, envelope, ct);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or CryptographicException or
                                           InvalidOperationException or ArgumentException or TaskCanceledException)
        {
            var terminal = envelope.Attempt >= envelope.MaximumAttempts;
            await signatures.ScheduleRetryAsync(envelope.EnvelopeRequestId, _workerId,
                RequiredLeaseId(envelope), envelope.Attempt,
                "DocuSignDeliveryFailed",
                "DocuSign could not complete the governed signature operation.",
                DateTimeOffset.UtcNow + IntegrationRetryPolicy.DelayForAttempt(envelope.Attempt), terminal, ct);
            logger.LogWarning("DocuSign envelope request {EnvelopeRequestId} failed on attempt {Attempt} with {ErrorType}.",
                envelope.EnvelopeRequestId, envelope.Attempt, IntegrationFailure.ErrorType(exception));
        }
    }

    private async ValueTask SendAsync(IServiceProvider services, HttpClient client, string token,
        DocuSignSettings settings, ExternalSignatureEnvelope envelope, CancellationToken ct)
    {
        var documents = services.GetRequiredService<IDocumentContentService>();
        var manifest = await documents.GetManifestAsync(envelope.TenantId, envelope.DocumentId, envelope.SourceVersionId, ct)
            ?? throw new InvalidOperationException("The source document version no longer exists.");
        var source = await documents.FindArtifactAsync(envelope.TenantId, envelope.DocumentId, envelope.SourceArtifactId, ct)
            ?? throw new InvalidOperationException("The source PDF artifact no longer exists.");
        if (!source.MediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("DocuSign requires a PDF source artifact.");
        if (source.PlaintextSizeBytes > options.MaximumDocumentBytes)
            throw new InvalidOperationException($"The PDF exceeds the configured {options.MaximumDocumentBytes} byte DocuSign limit.");
        await using var content = new MemoryStream((int)source.PlaintextSizeBytes);
        await documents.CopyArtifactToAsync(source, content, ct);
        var signers = envelope.Recipients.OrderBy(value => value.RoutingOrder).Select((recipient, index) => new
        {
            email = recipient.Email,
            name = recipient.Name,
            recipientId = (index + 1).ToString(),
            routingOrder = recipient.RoutingOrder.ToString(),
            tabs = new { signHereTabs = new[] { new { anchorString = recipient.AnchorText, anchorUnits = "pixels", anchorXOffset = "0", anchorYOffset = "0" } } }
        });
        var payload = new
        {
            transactionId = envelope.EnvelopeRequestId.ToString("N"),
            emailSubject = envelope.Subject,
            emailBlurb = envelope.Message,
            documents = new[] { new { documentBase64 = Convert.ToBase64String(content.ToArray()), name = source.OriginalFileName, fileExtension = "pdf", documentId = "1" } },
            recipients = new { signers },
            status = "sent"
        };
        using var request = Authorized(HttpMethod.Post,
            $"{settings.ApiBaseUri}/restapi/v2.1/accounts/{Uri.EscapeDataString(settings.AccountId)}/envelopes", token);
        request.Content = JsonContent.Create(payload);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw RemoteError("create envelope", response, string.Empty);
        var responseBody = await RequiredBodyAsync(response, "create envelope",
            ExternalHttpContentReader.ReferenceBodyLimitBytes, ct);
        using var responseJson = JsonDocument.Parse(responseBody);
        var externalId = responseJson.RootElement.GetProperty("envelopeId").GetString();
        if (string.IsNullOrWhiteSpace(externalId)) throw new JsonException("DocuSign envelope ID was missing.");
        await services.GetRequiredService<IExternalSignatureRepository>().MarkSentAsync(
            envelope.EnvelopeRequestId, _workerId, RequiredLeaseId(envelope), envelope.Attempt, externalId,
            DateTimeOffset.UtcNow.AddMinutes(settings.StatusPollMinutes), ct);
    }

    private async ValueTask SynchronizeAsync(IServiceProvider services, HttpClient client, string token,
        DocuSignSettings settings, ExternalSignatureEnvelope envelope, CancellationToken ct)
    {
        var baseUri = $"{settings.ApiBaseUri}/restapi/v2.1/accounts/{Uri.EscapeDataString(settings.AccountId)}/envelopes/{Uri.EscapeDataString(envelope.ExternalEnvelopeId!)}";
        using var statusRequest = Authorized(HttpMethod.Get, baseUri, token);
        using var statusResponse = await client.SendAsync(statusRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!statusResponse.IsSuccessStatusCode) throw RemoteError("read envelope", statusResponse, string.Empty);
        var body = await RequiredBodyAsync(statusResponse, "read envelope",
            ExternalHttpContentReader.ReferenceBodyLimitBytes, ct);
        using var statusJson = JsonDocument.Parse(body);
        var remote = statusJson.RootElement.GetProperty("status").GetString()?.ToLowerInvariant();
        var status = remote switch
        {
            "completed" => ExternalSignatureStatus.Completed,
            "delivered" => ExternalSignatureStatus.Delivered,
            "declined" => ExternalSignatureStatus.Declined,
            "voided" => ExternalSignatureStatus.Voided,
            _ => ExternalSignatureStatus.Sent
        };
        var repository = services.GetRequiredService<IExternalSignatureRepository>();
        await repository.MarkRemoteStatusAsync(envelope.ConnectionId, envelope.ExternalEnvelopeId!,
            status, remote, DateTimeOffset.UtcNow, _workerId,
            RequiredLeaseId(envelope), envelope.Attempt, ct);
        if (status != ExternalSignatureStatus.Completed) return;

        var documentService = services.GetRequiredService<IDocumentContentService>();
        var sourceItem = await ExternalSignatureArtifactIngestion.ResolveSourceContentItemAsync(
            documentService, envelope, ct);
        var provenance = $"docusign:{envelope.ExternalEnvelopeId}";
        var recoveredVersionId = await ExternalSignatureArtifactIngestion.FindPreviouslyCommittedReturnAsync(
            documentService, envelope, sourceItem.ContentItemId, provenance, ct);
        if (recoveredVersionId is Guid recovered)
        {
            await repository.MarkReturnedAsync(envelope.EnvelopeRequestId, _workerId,
                RequiredLeaseId(envelope), envelope.Attempt, recovered, DateTimeOffset.UtcNow, ct);
            return;
        }

        var signed = await DownloadAsync(client, token, $"{baseUri}/documents/combined",
            options.MaximumDocumentBytes, ct);
        var certificate = await DownloadAsync(client, token, $"{baseUri}/documents/certificate",
            options.MaximumDocumentBytes, ct);
        await using var signedStream = new MemoryStream(signed, writable: false);
        await using var certificateStream = new MemoryStream(certificate, writable: false);
        var returned = await ExternalSignatureArtifactIngestion.CommitReturnAsync(
            documentService, envelope, sourceItem,
            $"Completed DocuSign envelope {envelope.ExternalEnvelopeId}", $"docusign:{envelope.ExternalEnvelopeId}",
            [
                new DocumentArtifactUpload(signedStream, "signed-document.pdf", "application/pdf", DocumentArtifactType.Original),
                new DocumentArtifactUpload(certificateStream, "docusign-certificate.pdf", "application/pdf", DocumentArtifactType.Other, Ordinal: 1)
            ], ct);
        await repository.MarkReturnedAsync(envelope.EnvelopeRequestId, _workerId,
            RequiredLeaseId(envelope), envelope.Attempt, returned.Version.VersionId, DateTimeOffset.UtcNow, ct);
    }

    internal static async ValueTask<string> AcquireTokenAsync(HttpClient client, DocuSignSettings settings,
        DocuSignJwtCredential credential, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var audience = new Uri(settings.OAuthBaseUri).Host;
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
        var claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = credential.IntegrationKey, sub = credential.UserId, aud = audience,
            iat = now, exp = now + 3600, scope = "signature impersonation"
        }));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(credential.RsaPrivateKey);
        var unsigned = $"{header}.{claims}";
        var signature = Base64Url(rsa.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.OAuthBaseUri}/oauth/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = $"{unsigned}.{signature}"
            })
        };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw RemoteError("obtain OAuth token", response, string.Empty);
        var body = await RequiredBodyAsync(response, "obtain OAuth token",
            ExternalHttpContentReader.OAuthBodyLimitBytes, ct);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("access_token").GetString() ?? throw new JsonException("DocuSign access token was missing.");
    }

    private static async ValueTask<byte[]> DownloadAsync(HttpClient client, string token, string uri,
        long maximumBytes, CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get, uri, token);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw RemoteError("download completed artifact", response, string.Empty);
        return await ExternalHttpContentReader.ReadAsByteArrayAsync(response.Content, maximumBytes, ct)
            ?? throw new HttpRequestException("DocuSign completed artifact exceeded the configured size limit.");
    }
    private static async ValueTask<string> RequiredBodyAsync(HttpResponseMessage response, string operation,
        int maximumBytes, CancellationToken ct) =>
        await ExternalHttpContentReader.ReadAsStringAsync(response.Content, maximumBytes, ct)
        ?? throw new HttpRequestException($"DocuSign {operation} response exceeded the configured size limit.");
    private static HttpRequestMessage Authorized(HttpMethod method, string uri, string token)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }
    private static HttpRequestException RemoteError(string operation, HttpResponseMessage response, string _) =>
        new($"DocuSign could not {operation} (HTTP {(int)response.StatusCode}).");
    private static Guid RequiredLeaseId(ExternalSignatureEnvelope envelope) => envelope.LeaseId
        ?? throw new InvalidOperationException("The claimed DocuSign envelope has no lease identity.");
    private static string Base64Url(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public sealed record DocuSignWorkerOptions(int PollIntervalSeconds, int LeaseMinutes, long MaximumDocumentBytes)
{
    public static DocuSignWorkerOptions From(IConfiguration configuration) => new(
        Math.Clamp(configuration.GetValue("DocuSign:PollIntervalSeconds", 10), 2, 300),
        Math.Clamp(configuration.GetValue("DocuSign:LeaseMinutes", 5), 1, 60),
        Math.Clamp(configuration.GetValue("DocuSign:MaximumDocumentBytes", 25L * 1024 * 1024), 1L * 1024 * 1024, 100L * 1024 * 1024));
}

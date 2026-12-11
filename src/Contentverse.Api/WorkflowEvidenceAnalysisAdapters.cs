using System.Net.Http.Headers;
using System.Text.Json;
using Contentverse.Modules.Notifications;
using Contentverse.Modules.Workflows;

namespace Contentverse.Api;

internal sealed record WorkflowEvidenceAnalyzerOptions(
    Uri? Endpoint,
    string? SecretReference,
    IReadOnlySet<string> AllowedHosts,
    int MaximumResponseBytes);

internal sealed class FailClosedWorkflowEvidenceAnalyzer : IWorkflowEvidenceAnalyzer
{
    public ValueTask<WorkflowEvidenceAnalysisResult> AnalyzeAsync(
        WorkflowEvidenceProcessingLease evidence, Stream content,
        CancellationToken cancellationToken = default) => ValueTask.FromResult(new
            WorkflowEvidenceAnalysisResult(false, true, new Dictionary<string, string>
            {
                ["validation.status"] = "NeedsReview",
                ["analysis.code"] = "AnalyzerUnavailable"
            }, new Dictionary<string, string>()));
}

internal sealed class ProviderNeutralHttpWorkflowEvidenceAnalyzer(
    IHttpClientFactory clients,
    ISecretValueResolver secrets,
    WorkflowEvidenceAnalyzerOptions options) : IWorkflowEvidenceAnalyzer
{
    internal const string HttpClientName = "WorkflowEvidenceAnalyzer";

    public async ValueTask<WorkflowEvidenceAnalysisResult> AnalyzeAsync(
        WorkflowEvidenceProcessingLease evidence, Stream content,
        CancellationToken cancellationToken = default)
    {
        if (options.Endpoint is null || !IsAllowed(options.Endpoint, options.AllowedHosts))
            return Unavailable("AnalyzerEndpointRejected");
        var secret = string.IsNullOrWhiteSpace(options.SecretReference) ? null
            : await secrets.ResolveAsync(evidence.TenantId, options.SecretReference, cancellationToken);
        if (!string.IsNullOrWhiteSpace(options.SecretReference) && string.IsNullOrWhiteSpace(secret))
            return Unavailable("AnalyzerCredentialUnavailable");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, options.Endpoint);
            if (!string.IsNullOrWhiteSpace(secret))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            request.Headers.Add("Idempotency-Key", evidence.EvidenceProcessingJobId.ToString("N"));
            request.Headers.Add("X-Contentverse-Evidence-File", evidence.EvidenceFileId.ToString("N"));
            var multipart = new MultipartFormDataContent();
            var stream = new StreamContent(content);
            stream.Headers.ContentType = MediaTypeHeaderValue.Parse(evidence.MediaType);
            multipart.Add(stream, "file", evidence.FileName);
            multipart.Add(new StringContent(evidence.PlaintextSha256), "sha256");
            request.Content = multipart;
            using var response = await clients.CreateClient(HttpClientName).SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode) return Unavailable("AnalyzerHttpFailure");
            if (response.Content.Headers.ContentLength > options.MaximumResponseBytes)
                return Unavailable("AnalyzerResponseTooLarge");
            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var bounded = new MemoryStream(options.MaximumResponseBytes);
            var buffer = new byte[8192];
            while (true)
            {
                var read = await responseStream.ReadAsync(buffer, cancellationToken);
                if (read == 0) break;
                if (bounded.Length + read > options.MaximumResponseBytes)
                    return Unavailable("AnalyzerResponseTooLarge");
                await bounded.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
            bounded.Position = 0;
            using var document = await JsonDocument.ParseAsync(bounded,
                cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return Unavailable("AnalyzerResponseInvalid");
            var root = document.RootElement;
            var available = Boolean(root, "available", false);
            var requiresReview = Boolean(root, "requiresReview", true);
            var results = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var proposedFields = ReadProposedFields(root);
            Copy(root, results, "ocrStatus", "ocr.status");
            Copy(root, results, "ocrConfidence", "ocr.confidence");
            Copy(root, results, "classificationStatus", "classification.status");
            Copy(root, results, "classificationConfidence", "classification.confidence");
            Copy(root, results, "extractionStatus", "extraction.status");
            Copy(root, results, "extractionConfidence", "extraction.confidence");
            Copy(root, results, "fieldCount", "extraction.fieldCount");
            Copy(root, results, "validationStatus", "validation.status");
            results["analysis.provider"] = "ProviderNeutralHttp";
            if (!available) results["analysis.code"] = "AnalyzerUnavailable";
            return new(available, requiresReview, results, proposedFields);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException
            or IOException or JsonException or FormatException)
        {
            return Unavailable("AnalyzerUnavailable");
        }
    }

    private static bool IsAllowed(Uri endpoint, IReadOnlySet<string> allowedHosts) =>
        endpoint.IsAbsoluteUri && endpoint.Scheme is "https" or "http"
        && (endpoint.Scheme == "https" || endpoint.IsLoopback)
        && allowedHosts.Contains(endpoint.Host);

    private static bool Boolean(JsonElement root, string name, bool fallback) =>
        root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean() : fallback;

    private static void Copy(JsonElement root, IDictionary<string, string> target,
        string source, string destination)
    {
        if (!root.TryGetProperty(source, out var value)) return;
        var scalar = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
        if (!string.IsNullOrWhiteSpace(scalar) && scalar.Length <= 2_000)
            target[destination] = scalar;
    }

    private static IReadOnlyDictionary<string, string> ReadProposedFields(JsonElement root)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty("mappedFields", out var fields)
            || fields.ValueKind != JsonValueKind.Object) return values;
        foreach (var field in fields.EnumerateObject().Take(50))
        {
            if (string.IsNullOrWhiteSpace(field.Name) || field.Name.Length > 100) continue;
            var json = field.Value.GetRawText();
            if (json.Length <= 2_000) values[field.Name] = json;
        }
        return values;
    }

    private static WorkflowEvidenceAnalysisResult Unavailable(string code) =>
        new(false, true, new Dictionary<string, string>
        {
            ["validation.status"] = "NeedsReview", ["analysis.code"] = code
        }, new Dictionary<string, string>());
}

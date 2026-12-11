using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.Capture;

namespace Contentverse.Capture.Agent;

public static class CaptureSessionUploader
{
    private const string TokenHeader = "X-Contentverse-Capture-Token";
    private const int MaximumMetadataBytes = 1_048_576;

    public static async Task<CaptureAgentSession> GetSessionAsync(
        string api, Guid sessionId, string token, CancellationToken cancellationToken = default)
    {
        using var client = CreateClient(api, token);
        using var response = await SendAsync(client, HttpMethod.Get,
            $"api/capture-agent/sessions/{sessionId:D}", null, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Capture session validation failed: HTTP {(int)response.StatusCode}.");
        return await ReadMetadataAsync<CaptureAgentSession>(response, cancellationToken)
            ?? throw new InvalidDataException("Capture session configuration was empty.");
    }

    public static async Task<int> RunAsync(
        string api, Guid sessionId, string token, IScannerAdapter adapter, ScanRequest scanRequest,
        CancellationToken cancellationToken = default, int startOrdinal = 1, bool completeSession = true)
    {
        using var client = CreateClient(api, token);
        var pageCount = 0;
        await foreach (var page in adapter.ScanAsync(scanRequest, cancellationToken))
        {
            await using var contentStream = page.Content;
            var uploadOrdinal = startOrdinal + page.Ordinal - 1;
            using var request = new HttpRequestMessage(HttpMethod.Put,
                $"api/capture-agent/sessions/{sessionId:D}/pages/{uploadOrdinal}");
            request.Headers.Add(CaptureFileNameHeader.EncodedHeaderName, CaptureFileNameHeader.Encode(page.FileName));
            request.Content = new StreamContent(contentStream);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(page.MediaType);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Page {page.Ordinal} failed: HTTP {(int)response.StatusCode}.");

            pageCount++;
            AgentLog.Info($"Uploaded page {uploadOrdinal}: {page.FileName}");
            Console.WriteLine($"Uploaded {uploadOrdinal}: {page.FileName}");
        }

        if (pageCount == 0)
            throw new InvalidOperationException("The scanner did not return any pages.");

        if (!completeSession)
        {
            using var acquisition = await SendAsync(client, HttpMethod.Post,
                $"api/capture-agent/sessions/{sessionId:D}/acquisition-complete", null, cancellationToken);
            if (!acquisition.IsSuccessStatusCode)
                throw new InvalidOperationException($"Scan completion update failed: {(int)acquisition.StatusCode}.");
            AgentLog.Info($"Capture session {sessionId:D} has {pageCount} new page(s) ready for workstation review.");
            Console.WriteLine($"Capture session {sessionId:D} has {pageCount} new page(s) ready for workstation review.");
            return 0;
        }

        using var completion = await SendAsync(client, HttpMethod.Post,
            $"api/capture-agent/sessions/{sessionId:D}/complete",
            new { expectedPageCount = pageCount }, cancellationToken);
        if (!completion.IsSuccessStatusCode)
            throw new InvalidOperationException($"Completion failed: HTTP {(int)completion.StatusCode}.");

        AgentLog.Info($"Capture session {sessionId:D} queued with {pageCount} page(s).");
        Console.WriteLine($"Capture session {sessionId:D} queued with {pageCount} page(s).");
        return 0;
    }

    public static async Task<CaptureAgentCreatedSession> CreateWatchedSessionAsync(
        string api, Guid watchId, string watchToken, string sourceName, string sourceRelativePath,
        string sourceFingerprint, int expectedPageCount,
        IReadOnlyDictionary<string, string?>? sourceMetadata = null,
        CancellationToken cancellationToken = default)
    {
        using var client = CreateClient(api, watchToken);
        using var response = await SendAsync(client, HttpMethod.Post,
            $"api/capture-agent/watches/{watchId:D}/sessions",
            new { sourceName, sourceRelativePath, sourceFingerprint, expectedPageCount, sourceMetadata }, cancellationToken);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Conflict)
            throw new CaptureWatchEnrollmentUnavailableException("The watched-folder enrollment was revoked or its profile is unavailable.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Watched-folder session creation failed: HTTP {(int)response.StatusCode}.");
        return await ReadMetadataAsync<CaptureAgentCreatedSession>(response, cancellationToken)
            ?? throw new InvalidDataException("Watched-folder session response was empty.");
    }

    public static async Task UploadFilesAsync(
        string api, CaptureAgentCreatedSession created, IReadOnlyList<string> paths,
        CancellationToken cancellationToken = default)
    {
        using var client = CreateClient(api, created.AgentToken);
        for (var index = 0; index < paths.Count; index++)
        {
            var path = paths[index];
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var request = new HttpRequestMessage(HttpMethod.Put,
                $"api/capture-agent/sessions/{created.Session.SessionId:D}/pages/{index + 1}");
            request.Headers.Add(CaptureFileNameHeader.EncodedHeaderName,
                CaptureFileNameHeader.Encode(Path.GetFileName(path)));
            request.Content = new StreamContent(stream);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(MediaType(path));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Watched file '{Path.GetFileName(path)}' failed: HTTP {(int)response.StatusCode}.");
        }
        using var completion = await SendAsync(client, HttpMethod.Post,
            $"api/capture-agent/sessions/{created.Session.SessionId:D}/complete",
            new { expectedPageCount = paths.Count }, cancellationToken);
        if (!completion.IsSuccessStatusCode)
            throw new InvalidOperationException($"Watched-folder completion failed: HTTP {(int)completion.StatusCode}.");
    }

    public static async Task HeartbeatWatchAsync(
        string api, Guid watchId, string token, string? error, CancellationToken cancellationToken = default)
    {
        using var client = CreateClient(api, token);
        using var response = await SendAsync(client, HttpMethod.Post,
            $"api/capture-agent/watches/{watchId:D}/heartbeat", new { error }, cancellationToken);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Conflict)
            throw new CaptureWatchEnrollmentUnavailableException("The watched-folder enrollment was revoked or its profile is unavailable.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Watched-folder heartbeat failed: {(int)response.StatusCode}.");
    }

    public static async Task<CaptureWatchAgentConfiguration> GetWatchAsync(
        string api, Guid watchId, string token, CancellationToken cancellationToken = default)
    {
        using var client = CreateClient(api, token);
        using var response = await SendAsync(client, HttpMethod.Get,
            $"api/capture-agent/watches/{watchId:D}", null, cancellationToken);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Conflict)
            throw new CaptureWatchEnrollmentUnavailableException("The watched-folder enrollment was revoked or its profile is unavailable.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Watched-folder enrollment validation failed: HTTP {(int)response.StatusCode}.");
        return await ReadMetadataAsync<CaptureWatchAgentConfiguration>(response, cancellationToken)
            ?? throw new InvalidDataException("Watched-folder configuration was empty.");
    }

    private static string MediaType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".tif" or ".tiff" => "image/tiff",
        ".pdf" => "application/pdf",
        _ => throw new InvalidDataException($"Unsupported watched-folder file: {path}")
    };

    public static async Task TryReportFailureAsync(
        string api, Guid sessionId, string token, string failureCode, string failureMessage,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = CreateClient(api, token);
            using var response = await SendAsync(client, HttpMethod.Post,
                $"api/capture-agent/sessions/{sessionId:D}/fail",
                new { failureCode, failureMessage }, cancellationToken);
            if (!response.IsSuccessStatusCode)
                AgentLog.Info($"Capture failure report was not accepted: {(int)response.StatusCode}.");
        }
        catch (Exception exception)
        {
            AgentLog.Error(new InvalidOperationException("Capture failure could not be reported to Contentverse.", exception));
        }
    }

    public static async Task TryReportAcquisitionCompleteAsync(
        string api, Guid sessionId, string token, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = CreateClient(api, token);
            using var response = await SendAsync(client, HttpMethod.Post,
                $"api/capture-agent/sessions/{sessionId:D}/acquisition-complete", null, cancellationToken);
            if (!response.IsSuccessStatusCode)
                AgentLog.Info($"Capture acquisition completion was not accepted: {(int)response.StatusCode}.");
        }
        catch (Exception exception)
        {
            AgentLog.Error(new InvalidOperationException("Capture acquisition completion could not be reported.", exception));
        }
    }

    private static async ValueTask<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string uri, object? payload, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, uri);
        if (payload is not null) request.Content = JsonContent.Create(payload);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private static async ValueTask<T?> ReadMetadataAsync<T>(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is long declaredLength && declaredLength > MaximumMetadataBytes)
            throw new InvalidDataException("The capture API metadata response exceeded the configured size limit.");
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream(
            response.Content.Headers.ContentLength is long length ? (int)length : 16_384);
        var chunk = new byte[16_384];
        while (true)
        {
            var read = await source.ReadAsync(chunk, cancellationToken);
            if (read == 0) break;
            if (buffer.Length + read > MaximumMetadataBytes)
                throw new InvalidDataException("The capture API metadata response exceeded the configured size limit.");
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
        buffer.Position = 0;
        return await JsonSerializer.DeserializeAsync<T>(buffer, cancellationToken: cancellationToken);
    }

    private static HttpClient CreateClient(string api, string token)
    {
        if (!Uri.TryCreate(api.TrimEnd('/') + "/", UriKind.Absolute, out var baseAddress) ||
            baseAddress.Scheme is not ("http" or "https"))
            throw new ArgumentException("The capture API URL must be an absolute HTTP or HTTPS address.", nameof(api));
        var client = new HttpClient { BaseAddress = baseAddress, Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.Add(TokenHeader, token);
        return client;
    }
}

public sealed record CaptureAgentSession(
    Guid SessionId,
    string SourceKind,
    int? ExpectedPageCount,
    int PageCount,
    DateTimeOffset ExpiresAt,
    IReadOnlyDictionary<string, string> ScannerSettings);

public sealed record CaptureAgentCreatedSession(
    CaptureAgentSession Session,
    string AgentToken,
    bool AlreadyExisted = false,
    bool UploadRequired = true);
public sealed record CaptureWatchAgentConfiguration(
    Guid WatchId,
    Guid ProfileId,
    string Name,
    IReadOnlyDictionary<string, string> ScannerSettings,
    string DocumentNamePattern);

public sealed class CaptureWatchEnrollmentUnavailableException(string message) : InvalidOperationException(message);

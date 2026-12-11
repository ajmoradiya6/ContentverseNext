using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Forms;

namespace Contentverse.Api;

internal sealed record CloudflareTurnstileOptions(
    string SecretKey,
    IReadOnlySet<string> ExpectedHostnames,
    string? ExpectedAction);

internal sealed class CloudflareTurnstileCaptchaVerifier(
    IHttpClientFactory clients,
    CloudflareTurnstileOptions options) : IFormCaptchaVerifier
{
    internal const string HttpClientName = "FormsCloudflareTurnstile";

    public async ValueTask<FormCaptchaVerification> VerifyAsync(
        string token, string? remoteAddress, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2048)
            return new(false, "CaptchaRejected");

        var values = new Dictionary<string, string>
        {
            ["secret"] = options.SecretKey,
            ["response"] = token,
            ["idempotency_key"] = Guid.NewGuid().ToString()
        };
        if (System.Net.IPAddress.TryParse(remoteAddress, out var address))
            values["remoteip"] = address.ToString();

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "turnstile/v0/siteverify")
            {
                Content = new FormUrlEncodedContent(values)
            };
            using var response = await clients.CreateClient(HttpClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new(false, "CaptchaProviderUnavailable");

            var body = await ExternalHttpContentReader.ReadAsStringAsync(response.Content,
                ExternalHttpContentReader.MetadataBodyLimitBytes, cancellationToken);
            if (body is null)
                return new(false, "CaptchaProviderUnavailable");
            var result = JsonSerializer.Deserialize<TurnstileResponse>(body);
            if (result is null)
                return new(false, "CaptchaProviderUnavailable");
            if (!result.Success)
                return new(false, result.ErrorCodes?.Contains("internal-error", StringComparer.Ordinal) == true
                    ? "CaptchaProviderUnavailable"
                    : "CaptchaRejected");
            if (options.ExpectedHostnames.Count > 0 &&
                (string.IsNullOrWhiteSpace(result.Hostname) || !options.ExpectedHostnames.Contains(result.Hostname)))
                return new(false, "CaptchaRejected");
            if (!string.IsNullOrWhiteSpace(options.ExpectedAction) &&
                !string.Equals(options.ExpectedAction, result.Action, StringComparison.Ordinal))
                return new(false, "CaptchaRejected");
            return new(true, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new(false, "CaptchaProviderUnavailable");
        }
    }

    private sealed record TurnstileResponse(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("hostname")] string? Hostname,
        [property: JsonPropertyName("action")] string? Action,
        [property: JsonPropertyName("error-codes")] string[]? ErrorCodes);
}

internal sealed record ClamAvFormScannerOptions(
    string Host,
    int Port,
    TimeSpan ConnectTimeout,
    TimeSpan ScanTimeout,
    int ChunkSizeBytes,
    long MaximumStreamBytes);

internal sealed class ClamAvFormMalwareScanner(ClamAvFormScannerOptions options) : IFormMalwareScanner
{
    private static readonly byte[] Command = "zINSTREAM\0"u8.ToArray();

    public async ValueTask<FormMalwareScanResult> ScanAsync(
        FormUploadScanLease upload, Stream content, CancellationToken cancellationToken = default)
    {
        if (upload.SizeBytes <= 0 || upload.SizeBytes > options.MaximumStreamBytes)
            return new(FormMalwareScanVerdict.Unavailable, "ScannerSizeLimit", null);

        try
        {
            using var client = new TcpClient();
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                connect.CancelAfter(options.ConnectTimeout);
                await client.ConnectAsync(options.Host, options.Port, connect.Token);
            }

            await using var network = client.GetStream();
            using var scan = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            scan.CancelAfter(options.ScanTimeout);
            await network.WriteAsync(Command, scan.Token);

            var buffer = new byte[options.ChunkSizeBytes];
            var lengthPrefix = new byte[4];
            long total = 0;
            while (true)
            {
                var read = await content.ReadAsync(buffer, scan.Token);
                if (read == 0) break;
                total = checked(total + read);
                if (total > options.MaximumStreamBytes)
                    return new(FormMalwareScanVerdict.Unavailable, "ScannerSizeLimit", null);
                BinaryPrimitives.WriteUInt32BigEndian(lengthPrefix, checked((uint)read));
                await network.WriteAsync(lengthPrefix, scan.Token);
                await network.WriteAsync(buffer.AsMemory(0, read), scan.Token);
            }
            Array.Clear(lengthPrefix);
            await network.WriteAsync(lengthPrefix, scan.Token);
            await network.FlushAsync(scan.Token);

            var response = await ReadResponseAsync(network, scan.Token);
            if (response.EndsWith(" OK", StringComparison.Ordinal))
                return new(FormMalwareScanVerdict.Clean, "ClamAvClean", null);
            if (response.EndsWith(" FOUND", StringComparison.Ordinal))
                return new(FormMalwareScanVerdict.Infected, "MalwareDetected", null);
            return new(FormMalwareScanVerdict.Unavailable, "ScannerProtocolError", null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is SocketException or IOException or OperationCanceledException or OverflowException)
        {
            return new(FormMalwareScanVerdict.Unavailable, "ScannerUnavailable", null);
        }
    }

    private static async Task<string> ReadResponseAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new List<byte>(128);
        var single = new byte[1];
        while (bytes.Count < 4096)
        {
            var read = await stream.ReadAsync(single, cancellationToken);
            if (read == 0 || single[0] == 0 || single[0] == (byte)'\n') break;
            bytes.Add(single[0]);
        }
        return Encoding.UTF8.GetString(bytes.ToArray()).Trim();
    }
}

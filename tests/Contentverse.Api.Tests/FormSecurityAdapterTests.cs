using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Contentverse.Modules.Forms;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class FormSecurityAdapterTests
{
    [Fact]
    public void Public_rate_limit_partition_binds_client_and_hashes_capability()
    {
        var first=FormPublicRateLimiting.PartitionKey(IPAddress.Parse("203.0.113.20"),"/api/public/forms/opaque-secret/submissions");
        var same=FormPublicRateLimiting.PartitionKey(IPAddress.Parse("203.0.113.20"),"/api/public/forms/opaque-secret");
        var otherClient=FormPublicRateLimiting.PartitionKey(IPAddress.Parse("203.0.113.21"),"/api/public/forms/opaque-secret");
        var otherCapability=FormPublicRateLimiting.PartitionKey(IPAddress.Parse("203.0.113.20"),"/api/public/forms/another-secret");

        Assert.Equal(first,same);
        Assert.NotEqual(first,otherClient);
        Assert.NotEqual(first,otherCapability);
        Assert.DoesNotContain("opaque-secret",first);
        Assert.Equal(
            FormPublicRateLimiting.PartitionKey(IPAddress.Parse("203.0.113.20"),"/api/public/forms/invitations/invite-secret"),
            FormPublicRateLimiting.PartitionKey(IPAddress.Parse("203.0.113.20"),"/api/public/forms/invitations/invite-secret/submissions"));
    }

    [Fact]
    public async Task Turnstile_accepts_valid_host_action_and_sends_remote_address()
    {
        string? posted = null;
        var handler = new StubHandler(async request =>
        {
            posted = await request.Content!.ReadAsStringAsync();
            return Json(HttpStatusCode.OK, """{"success":true,"hostname":"forms.example.test","action":"contentverse_form","error-codes":[]}""");
        });
        var verifier = new CloudflareTurnstileCaptchaVerifier(
            new SingleClientFactory(new HttpClient(handler) { BaseAddress = new Uri("https://challenges.cloudflare.com/") }),
            new("secret", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "forms.example.test" }, "contentverse_form"));

        var result = await verifier.VerifyAsync("valid-token", "203.0.113.20");

        Assert.True(result.Accepted);
        Assert.Contains("response=valid-token", posted);
        Assert.Contains("remoteip=203.0.113.20", posted);
        Assert.Contains("idempotency_key=", posted);
    }

    [Theory]
    [InlineData("""{"success":false,"error-codes":["invalid-input-response"]}""", "CaptchaRejected")]
    [InlineData("""{"success":false,"error-codes":["internal-error"]}""", "CaptchaProviderUnavailable")]
    [InlineData("""{"success":true,"hostname":"wrong.example.test","action":"contentverse_form"}""", "CaptchaRejected")]
    [InlineData("""{"success":true,"hostname":"forms.example.test","action":"wrong"}""", "CaptchaRejected")]
    public async Task Turnstile_fails_closed_for_invalid_or_untrusted_responses(string body, string code)
    {
        var verifier = new CloudflareTurnstileCaptchaVerifier(
            new SingleClientFactory(new HttpClient(new StubHandler(_ => Task.FromResult(Json(HttpStatusCode.OK, body))))
                { BaseAddress = new Uri("https://challenges.cloudflare.com/") }),
            new("secret", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "forms.example.test" }, "contentverse_form"));

        var result = await verifier.VerifyAsync("untrusted-token", null);

        Assert.False(result.Accepted);
        Assert.Equal(code, result.ErrorCode);
    }

    [Theory]
    [InlineData("stream: OK\0", FormMalwareScanVerdict.Clean, "ClamAvClean")]
    [InlineData("stream: Win.Test.EICAR_HDB-1 FOUND\0", FormMalwareScanVerdict.Infected, "MalwareDetected")]
    public async Task ClamAv_streams_content_and_maps_terminal_verdicts(
        string response, FormMalwareScanVerdict verdict, string code)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        byte[]? received = null;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            var command = new byte[10];
            await ReadExactlyAsync(stream, command);
            Assert.Equal("zINSTREAM\0", Encoding.ASCII.GetString(command));
            using var content = new MemoryStream();
            var prefix = new byte[4];
            while (true)
            {
                await ReadExactlyAsync(stream, prefix);
                var length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
                if (length == 0) break;
                var chunk = new byte[checked((int)length)];
                await ReadExactlyAsync(stream, chunk);
                await content.WriteAsync(chunk);
            }
            received = content.ToArray();
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response));
        });
        try
        {
            var bytes = "external customer evidence"u8.ToArray();
            var scanner = new ClamAvFormMalwareScanner(new("127.0.0.1", port,
                TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), 4096, 1024 * 1024));

            var result = await scanner.ScanAsync(Lease(bytes.Length), new MemoryStream(bytes));
            await server;

            Assert.Equal(verdict, result.Verdict);
            Assert.Equal(code, result.Code);
            Assert.Equal(bytes, received);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ClamAv_fails_closed_when_daemon_is_unavailable()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var scanner = new ClamAvFormMalwareScanner(new("127.0.0.1", port,
            TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5), 4096, 1024));

        var result = await scanner.ScanAsync(Lease(4), new MemoryStream("test"u8.ToArray()));

        Assert.Equal(FormMalwareScanVerdict.Unavailable, result.Verdict);
        Assert.Equal("ScannerUnavailable", result.Code);
    }

    private static FormUploadScanLease Lease(long size) => new(Guid.NewGuid(), "tenant", Guid.NewGuid(),
        "evidence.pdf", "application/pdf", "storage", "object", "key", size, new string('a', 64), Guid.NewGuid(), 1);

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private static async Task ReadExactlyAsync(Stream stream, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset));
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
    }

    private sealed class SingleClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request);
    }
}

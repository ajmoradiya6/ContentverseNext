using Contentverse.Modules.Licensing;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class VendorDiagnosticsTests
{
    [Fact]
    public async Task Local_diagnostics_groups_errors_and_redacts_secrets()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"contentverse-diagnostics-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var now = DateTimeOffset.UtcNow;
            await File.WriteAllTextAsync(Path.Combine(directory, "document-worker.stderr.log"),
                $"{now:yyyy-MM-ddTHH:mm:ss.fffZ} ERROR Storage request failed trace_id=test-trace correlation_id=test-correlation password=private-value Authorization: Bearer abc.def.ghi\n" +
                $"{now:yyyy-MM-ddTHH:mm:ss.fffZ} ERROR Storage request failed trace_id=test-trace correlation_id=test-correlation password=another-value Authorization: Bearer xyz.abc.def\n");
            var service = new LokiVendorDiagnosticsService(new UnusedHttpClientFactory(), Options.Create(new VendorDiagnosticsOptions
            {
                Enabled = false,
                LocalFilesEnabled = true,
                LocalLogDirectory = directory,
                MaximumEntries = 100,
                MaximumRangeHours = 24
            }), new TestHostEnvironment(directory), NullLogger<LokiVendorDiagnosticsService>.Instance);

            var snapshot = await service.QueryAsync(new(null, null, null, null, VendorDiagnosticLevel.Warning,
                null, null, now.AddMinutes(-1), now.AddMinutes(1), 100));

            Assert.True(snapshot.Configured);
            Assert.Equal("Local log files", snapshot.Backend);
            Assert.Equal(2, snapshot.ErrorCount);
            Assert.Single(snapshot.Groups);
            Assert.Equal(2, snapshot.Groups[0].Occurrences);
            var trace = Assert.Single(snapshot.Traces);
            Assert.Equal("test-trace", trace.TraceId);
            Assert.Equal(2, trace.EventCount);
            Assert.True(trace.Failed);
            Assert.All(snapshot.Entries, value =>
            {
                Assert.Contains("[REDACTED]", value.Message);
                Assert.DoesNotContain("private-value", value.Message);
                Assert.DoesNotContain("another-value", value.Message);
                Assert.DoesNotContain("abc.def.ghi", value.Message);
            });

            var incident = new VendorIncidentDetail(new(Guid.NewGuid(), VendorIncidentSourceType.Service,
                "document-worker", "Document Worker", "Document Worker failure", "Storage request failed",
                VendorIncidentSeverity.High, VendorIncidentStatus.Open, 0, now, now, null), [], []);
            var context = await service.QueryIncidentAsync(incident);
            Assert.Equal(2, context.Diagnostics.Entries.Count);
            Assert.Single(context.Diagnostics.Traces);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private sealed class UnusedHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("Loki should not be called by this test.");
    }

    private sealed class TestHostEnvironment(string contentRootPath) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Contentverse.Api.Tests";
        public string ContentRootPath { get; set; } = contentRootPath;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

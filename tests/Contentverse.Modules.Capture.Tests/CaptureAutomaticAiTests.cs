using Contentverse.Modules.DocumentTypes;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Contentverse.Worker.BatchScanning;

namespace Contentverse.Modules.Capture.Tests;

public sealed class CaptureAutomaticAiTests
{
    private static Dictionary<string, string> Settings(string mode = "Automatic") => new()
    {
        [CaptureSessionSettings.AiProcessingMode] = mode,
        [CaptureSessionSettings.AiClassifyDocuments] = "true",
        [CaptureSessionSettings.AiExtractMetadata] = "true",
        [CaptureSessionSettings.MetadataPopulationMode] = "Manual",
        [CaptureSessionSettings.ContentSearchMode] = "Disabled"
    };

    [Fact]
    public void Automatic_ai_replaces_ocr_extraction_without_forcing_text_recognition()
    {
        var settings = Settings();
        Assert.True(CaptureSessionSettings.UsesMixedDocumentTypes(settings));
        Assert.True(CaptureSessionSettings.UsesAutomaticAiExtraction(settings));
        Assert.False(CaptureSessionSettings.UsesOcrMetadata(settings));
        Assert.False(CaptureSessionSettings.RequiresTextRecognition(settings));
        Assert.False(CaptureSessionSettings.RequiresMetadataConfirmation(settings));
        settings[CaptureSessionSettings.ContentSearchMode] = "ViewerOnly";
        Assert.True(CaptureSessionSettings.RequiresTextRecognition(settings));
        settings[CaptureSessionSettings.MetadataPopulationMode] = "Assisted";
        Assert.True(CaptureSessionSettings.RequiresMetadataConfirmation(settings));
        Assert.False(CaptureSessionSettings.UsesOcrMetadata(settings));
    }

    [Theory]
    [InlineData("Manual")]
    [InlineData("OnDemand")]
    public void Other_ai_modes_keep_manual_and_ocr_policies(string mode)
    {
        var settings = Settings(mode);
        Assert.False(CaptureSessionSettings.UsesAutomaticAiExtraction(settings));
        Assert.False(CaptureSessionSettings.UsesMixedDocumentTypes(settings));
        Assert.True(CaptureSessionSettings.RequiresMetadataConfirmation(settings));
        settings[CaptureSessionSettings.MetadataPopulationMode] = "Automatic";
        Assert.True(CaptureSessionSettings.UsesOcrMetadata(settings));
    }

    [Fact]
    public void Classification_rejects_outside_schema_and_separator_conflict()
    {
        var type = Type();
        var result = CaptureAutomaticAi.Classify("""{"documentTypeCode":"Invoice","confidence":0.99}""", [type], null);
        Assert.Equal(type.DocumentTypeId, result.DocumentTypeId);
        Assert.Equal(type.RowVersion, result.RowVersion);
        Assert.Throws<InvalidDataException>(() => CaptureAutomaticAi.Classify(
            """{"documentTypeCode":"Unknown","confidence":1}""", [type], null));
        Assert.Throws<InvalidDataException>(() => CaptureAutomaticAi.Classify(
            """{"documentTypeCode":"Invoice","confidence":1}""", [type], "Other"));
    }

    [Fact]
    public void Extraction_preserves_source_defaults_review_and_redacts_raw_evidence()
    {
        var result = CaptureAutomaticAi.Extract(
            """{"values":{"number":"AI-1","amount":40},"confidence":0.8,"evidence":["private document text"]}""",
            Type(), new Dictionary<string, string?> { ["number"] = "\"SOURCE-1\"" },
            new Dictionary<string, string?> { ["amount"] = "42" });
        Assert.Equal("\"SOURCE-1\"", result.Metadata["number"]);
        Assert.Equal("42", result.Metadata["amount"]);
        Assert.False(result.HasValidationErrors);
        Assert.DoesNotContain("private document text", result.ResultJson);
    }

    [Fact]
    public void Extraction_checks_required_fields_types_and_confidence()
    {
        var result = CaptureAutomaticAi.Extract("""{"values":{"number":"AI-1","amount":40},"confidence":0.4}""",
            Type(), new Dictionary<string, string?>(), new Dictionary<string, string?>());
        Assert.Equal(0.4m, result.Confidence);
        Assert.True(CaptureAutomationPolicy.RequiresReview(result.Confidence, 0.95m, false));
        var invalid = CaptureAutomaticAi.Extract("""{"values":{"amount":"not a number"},"confidence":1}""",
            Type(), new Dictionary<string, string?>(), new Dictionary<string, string?>());
        Assert.True(invalid.HasValidationErrors);
        Assert.Throws<InvalidDataException>(() => CaptureAutomaticAi.Extract("""{"values":{"invented":"x"},"confidence":1}""",
            Type(), new Dictionary<string, string?>(), new Dictionary<string, string?>()));
    }

    [Fact]
    public void Laptop_ai_timeout_allows_one_hundred_minutes() => Assert.Equal(6000, new CaptureAiOptions().TimeoutSeconds);

    [Theory]
    [InlineData("RelevantPages", 2)]
    [InlineData("FirstPage", 1)]
    public async Task Automatic_inference_runs_without_review_job_and_obeys_worker_limit(string scope, int expectedImages)
    {
        var settings = Settings();
        settings[CaptureSessionSettings.AiPageSelectionMode] = scope;
        var type = Type();
        var session = Session(settings, type);
        var candidate = Candidate(session, type);
        var path = Path.GetTempFileName();
        await File.WriteAllBytesAsync(path, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/l9sAAAAASUVORK5CYII="));
        var handler = new FakeQwen();
        var processor = new CaptureAiInferenceProcessor(null!, null!, null!, null!, null!,
            new FakeClients(handler), Options.Create(new CaptureAiOptions { Enabled = true, MaximumImagesPerRequest = 2 }),
            NullLogger<CaptureAiInferenceProcessor>.Instance);
        var pages = Enumerable.Range(1, 3).Select(i => new CaptureAutomationPage(i, "page.png", "image/png", path)).ToArray();
        try
        {
            var classification = await processor.InferAutomaticAsync(session, candidate, CaptureAiCapability.ClassifyDocument,
                pages, [type], CancellationToken.None);
            Assert.Equal(type.DocumentTypeId, CaptureAutomaticAi.Classify(classification, [type], null).DocumentTypeId);
            Assert.Equal(expectedImages, handler.ImageCount);
            Assert.Contains(type.DocumentTypeId.ToString(), handler.Prompt);
            handler.Extraction = true;
            var extraction = await processor.InferAutomaticAsync(session, candidate, CaptureAiCapability.ExtractMetadata,
                pages, [type], CancellationToken.None);
            Assert.Contains("number", handler.Prompt);
            Assert.Contains("Extract all configured fields together", handler.Prompt);
            Assert.Contains("DD/MM/YYYY", handler.Prompt);
            Assert.Contains("Do not return evidence", handler.Prompt);
            Assert.False(CaptureAutomaticAi.Extract(extraction, type, session.DefaultMetadata, candidate.MetadataOverrides).HasValidationErrors);
            Assert.Equal(2, handler.Calls);
            settings[CaptureSessionSettings.AiPageSelectionMode] = "EntireDocument";
            await Assert.ThrowsAsync<InvalidDataException>(async () => await processor.InferAutomaticAsync(session, candidate,
                CaptureAiCapability.ExtractMetadata, pages, [type], CancellationToken.None));
            Assert.Equal(2, handler.Calls);
            settings[CaptureSessionSettings.AiProcessingMode] = "Manual";
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await processor.InferAutomaticAsync(session, candidate,
                CaptureAiCapability.ExtractMetadata, pages, [type], CancellationToken.None));
            Assert.Equal(2, handler.Calls);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(401, "AiProviderAuthenticationFailed")]
    [InlineData(429, "AiProviderRateLimited")]
    [InlineData(503, "AiProviderServerError")]
    public async Task Inference_preserves_provider_http_failure_without_echoing_response_body(int status, string code)
    {
        var type = Type();
        var session = Session(Settings(), type);
        var path = Path.GetTempFileName();
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        var handler = new FakeQwen { FailureStatus = (HttpStatusCode)status };
        var processor = new CaptureAiInferenceProcessor(null!, null!, null!, null!, null!,
            new FakeClients(handler), Options.Create(new CaptureAiOptions { Enabled = true }),
            NullLogger<CaptureAiInferenceProcessor>.Instance);
        try
        {
            var error = await Assert.ThrowsAsync<CaptureAiProviderException>(async () =>
                await processor.InferAutomaticAsync(session, Candidate(session, type), CaptureAiCapability.ExtractMetadata,
                    [new CaptureAutomationPage(1, "page.png", "image/png", path)], [type], CancellationToken.None));
            Assert.Equal(code, error.ErrorCode);
            Assert.Equal((HttpStatusCode)status, error.StatusCode);
            Assert.Contains("at least 60 seconds", error.Message);
            Assert.DoesNotContain("sensitive-provider-body", error.Message);
        }
        finally { File.Delete(path); }
    }
    private sealed class FakeClients(FakeQwen handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }
    private sealed class FakeQwen : HttpMessageHandler
    {
        public HttpStatusCode? FailureStatus { get; set; }
        public bool Extraction { get; set; }
        public int Calls { get; private set; }
        public int ImageCount { get; private set; }
        public string Prompt { get; private set; } = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (FailureStatus is { } status)
            {
                var response = new HttpResponseMessage(status) { Content = new StringContent("sensitive-provider-body") };
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
                return response;
            }
            Assert.Equal("http://127.0.0.1:8000/v1/chat/completions", request.RequestUri!.ToString());
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var content = body.RootElement.GetProperty("messages")[1].GetProperty("content");
            ImageCount = content.EnumerateArray().Count(item => item.GetProperty("type").GetString() == "image_url");
            Prompt = content[0].GetProperty("text").GetString()!;
            var result = Extraction ? """{"values":{"number":"AI-1","amount":40},"confidence":0.99}"""
                : """{"documentTypeCode":"Invoice","confidence":0.99}""";
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
            { choices = new[] { new { message = new { content = result } } } })) };
        }
    }
    private static CaptureSession Session(Dictionary<string, string> settings, DocumentTypeDefinition type) => new(
        Guid.NewGuid(), "tenant", Guid.NewGuid(), CaptureSourceKind.DesktopAgent, Guid.NewGuid(), null,
        type.DocumentTypeId, type.RowVersion, null, null, "Batch", null, new Dictionary<string, string?>(), settings,
        0.95m, "user", CaptureSessionStatus.Processing, 3, 3, 100, null, null, null, null, null, false,
        DateTimeOffset.UtcNow.AddMinutes(30), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null);
    private static CaptureDocumentCandidate Candidate(CaptureSession session, DocumentTypeDefinition type) => new(
        Guid.NewGuid(), "tenant", session.SessionId, 1, [1, 2, 3], null, new(null, null, new Dictionary<string, string>()),
        1m, new Dictionary<string, string?>(), new Dictionary<string, string?>(), null, null, type.DocumentTypeId,
        type.RowVersion, null, null, CaptureCandidateStatus.Detected, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private static DocumentTypeDefinition Type() => new(Guid.NewGuid(), "tenant", "Invoice",
        DocumentTypeLifecycleStatus.Active, 3, "Invoice", null, null, DocumentTypeRoomScope.AllRooms,
        null, true, null, null, [], [Field("number", DocumentMetadataFieldType.Text), Field("amount", DocumentMetadataFieldType.Currency)],
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    private static DocumentMetadataFieldDefinition Field(string key, DocumentMetadataFieldType type) =>
        new(Guid.NewGuid(), key, key, type, 1, true, true, false, DocumentFieldUniquenessScope.None, null, [], null, false);
}
